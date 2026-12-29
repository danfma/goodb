using System.Collections.Generic;
using Goodb.Core.Persistence;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Tracks deferred <c>SAVEPOINT</c> and <c>RELEASE SAVEPOINT</c> commands inside a session-owned transaction so
/// <c>RELEASE</c> travels in the batch of the next statement (or is released implicitly by <c>COMMIT</c>) without an
/// extra network round trip. Never used over a caller-owned connection (051), where external code may issue savepoints,
/// failing statements, readers, or dispose the session without passing through Goodb.
/// </summary>
internal sealed class DeferredCheckpoints
{
    private readonly List<DeferredCheckpoint> _active = [];
    private readonly List<PendingStep> _pending = [];

    private int _nextSequence;

    public bool HasPending => _pending.Count > 0;

    public DeferredCheckpoint Create(
        PostgreSqlSession session,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction
    )
    {
        var checkpoint = new DeferredCheckpoint(
            session,
            transaction,
            SavepointName.NextOf(connection),
            ++_nextSequence
        );

        _active.Add(checkpoint);
        _pending.Add(new PendingStep(PendingKind.Save, checkpoint));

        return checkpoint;
    }

    public CheckpointPreamble QueueRelease(
        DeferredCheckpoint checkpoint,
        out bool mustReleaseOnServer
    )
    {
        // Out-of-order or repeated commit of a checkpoint that is no longer active (superseded by an outer savepoint,
        // already released, or already rolled back): flush older pending ops and execute eagerly so PostgreSQL
        // reports 3B001 immediately without poisoning _pending.
        if (checkpoint.IsSuperseded || !_active.Remove(checkpoint))
        {
            mustReleaseOnServer = true;

            return PreparePreamble();
        }

        mustReleaseOnServer = false;
        SupersedeNestedAfter(checkpoint.Sequence);

        if (!checkpoint.IsSent)
        {
            RemovePendingOf(checkpoint);

            return default;
        }

        _pending.Add(new PendingStep(PendingKind.Release, checkpoint));

        return default;
    }

    public CheckpointPreamble PrepareForRollback(
        DeferredCheckpoint checkpoint,
        out bool needsServerRollback
    )
    {
        // Out-of-order or repeated rollback of a checkpoint that is no longer active: do NOT disturb newer
        // active/pending checkpoints created after it ended.
        if (checkpoint.IsSuperseded || !_active.Remove(checkpoint))
        {
            needsServerRollback = true;

            return PreparePreamble();
        }

        SupersedeNestedAfter(checkpoint.Sequence);

        if (!checkpoint.IsSent)
        {
            RemovePendingOf(checkpoint);
            needsServerRollback = false;

            return default;
        }

        RemovePendingOf(checkpoint);
        needsServerRollback = true;

        return PreparePreamble();
    }

    public CheckpointPreamble PreparePreamble()
    {
        if (_pending.Count == 0)
        {
            return default;
        }

        var commands = new string[_pending.Count];
        var saveCount = 0;

        for (var i = 0; i < _pending.Count; i++)
        {
            var step = _pending[i];

            if (step.Kind == PendingKind.Save)
            {
                saveCount++;
                commands[i] = "SAVEPOINT " + step.Checkpoint.Name.Value;
            }
            else
            {
                commands[i] = "RELEASE SAVEPOINT " + step.Checkpoint.Name.Value;
            }
        }

        var saves = saveCount == 0 ? [] : new DeferredCheckpoint[saveCount];
        var next = 0;

        for (var i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Kind == PendingKind.Save)
            {
                saves[next++] = _pending[i].Checkpoint;
            }
        }

        return new CheckpointPreamble(this, saves, commands);
    }

    public void Clear()
    {
        _active.Clear();
        _pending.Clear();
    }

    internal void ConfirmDispatched(DeferredCheckpoint[] saves)
    {
        foreach (var save in saves)
        {
            save.MarkSent();
        }

        _pending.Clear();
    }

    private void RemovePendingOf(DeferredCheckpoint checkpoint) =>
        _pending.RemoveAll(x => ReferenceEquals(x.Checkpoint, checkpoint));

    // In PostgreSQL, releasing or rolling back an outer savepoint destroys every savepoint created after it, whether
    // already sent or still queued.
    private void SupersedeNestedAfter(int sequence)
    {
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            if (_active[i].Sequence > sequence)
            {
                _active[i].MarkSuperseded();
                _active.RemoveAt(i);
            }
        }

        _pending.RemoveAll(x => x.Checkpoint.Sequence > sequence);
    }

    private enum PendingKind
    {
        Save,
        Release,
    }

    private readonly record struct PendingStep(PendingKind Kind, DeferredCheckpoint Checkpoint);
}
