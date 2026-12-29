using System.Collections.Generic;
using Goodb.Abstractions.Providers;
using Goodb.Core.Persistence;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// A checkpoint inside a session-owned PostgreSQL transaction whose <c>SAVEPOINT</c> and <c>RELEASE SAVEPOINT</c>
/// travel with statements instead of taking separate round trips.
/// </summary>
internal sealed class DeferredCheckpoint(
    PostgreSqlSession session,
    NpgsqlTransaction transaction,
    SavepointName name,
    int sequence
) : IDbCheckpoint
{
    public SavepointName Name => name;

    public int Sequence => sequence;

    public bool IsSent { get; private set; }

    public bool IsSuperseded { get; private set; }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken = default) =>
        session.ReleaseDeferredAsync(this, cancellationToken);

    public ValueTask RollbackAsync() => session.RollbackDeferredAsync(this);

    public void MarkSent() => IsSent = true;

    public void MarkSuperseded() => IsSuperseded = true;

    public Task ReleaseOnServerAsync(CancellationToken cancellationToken) =>
        transaction.ReleaseAsync(name, cancellationToken);

    public async Task RollbackOnServerAsync()
    {
        await transaction.RollbackAsync(name, CancellationToken.None).ConfigureAwait(false);
        await transaction.ReleaseAsync(name, CancellationToken.None).ConfigureAwait(false);
    }
}

/// <summary>
/// A snapshot of deferred <c>SAVEPOINT</c> / <c>RELEASE SAVEPOINT</c> commands prepared for a batch. Pending state is
/// only committed via <see cref="MarkDispatched"/> once the batch has been constructed and is ready to send, so a
/// pre-send failure (such as a parameter converter throwing) leaves the checkpoint queue intact.
/// </summary>
internal readonly struct CheckpointPreamble
{
    private readonly DeferredCheckpoints? _owner;
    private readonly DeferredCheckpoint[]? _saves;
    private readonly string[]? _commands;

    internal CheckpointPreamble(
        DeferredCheckpoints owner,
        DeferredCheckpoint[] saves,
        string[] commands
    )
    {
        _owner = owner;
        _saves = saves;
        _commands = commands;
    }

    public bool IsEmpty => _commands is null or { Length: 0 };

    public void AddTo(NpgsqlBatch batch)
    {
        if (_commands is null)
        {
            return;
        }

        foreach (var sql in _commands)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(sql));
        }
    }

    public void MarkDispatched()
    {
        if (_owner is null || _saves is null)
        {
            return;
        }

        _owner.ConfirmDispatched(_saves);
    }
}

/// <summary>
/// Tracks deferred <c>SAVEPOINT</c> and <c>RELEASE SAVEPOINT</c> commands inside a session-owned transaction so
/// <c>RELEASE</c> travels in the batch of the next statement (or is released implicitly by <c>COMMIT</c>) without an
/// extra network round trip. Never used over a caller-owned connection (051), where external code may issue savepoints,
/// failing statements, readers, or dispose the session without passing through Goodb.
/// </summary>
internal sealed class DeferredCheckpoints
{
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

        _pending.Add(new PendingStep(PendingKind.Save, checkpoint));

        return checkpoint;
    }

    public CheckpointPreamble QueueRelease(
        DeferredCheckpoint checkpoint,
        out bool mustReleaseOnServer
    )
    {
        // Out-of-order commit of a checkpoint whose outer savepoint was already released or rolled back: flush any
        // older pending RELEASE first and execute this RELEASE eagerly so PostgreSQL reports 3B001 immediately.
        if (checkpoint.IsSuperseded || HasOlderPendingRelease(checkpoint.Sequence))
        {
            mustReleaseOnServer = true;

            return PreparePreamble();
        }

        mustReleaseOnServer = false;

        if (!checkpoint.IsSent)
        {
            var index = FindUnsentSave(checkpoint);

            if (index >= 0)
            {
                MarkSupersededAfter(index);
                _pending.RemoveRange(index, _pending.Count - index);
            }

            return default;
        }

        // In PostgreSQL, releasing an outer savepoint automatically destroys every savepoint created after it.
        RemoveNestedAfter(checkpoint.Sequence);
        _pending.Add(new PendingStep(PendingKind.Release, checkpoint));

        return default;
    }

    public CheckpointPreamble PrepareForRollback(
        DeferredCheckpoint checkpoint,
        out bool needsServerRollback
    )
    {
        if (!checkpoint.IsSent && !checkpoint.IsSuperseded)
        {
            var index = FindUnsentSave(checkpoint);

            if (index >= 0)
            {
                MarkSupersededAfter(index);
                _pending.RemoveRange(index, _pending.Count - index);
            }

            needsServerRollback = false;

            return default;
        }

        // Drop pending work nested inside or at this checkpoint; rolling back destroys it on the server anyway.
        RemoveNestedAfter(checkpoint.Sequence);
        _pending.RemoveAll(x => x.Checkpoint.Sequence == checkpoint.Sequence);
        needsServerRollback = true;

        // If an older outer savepoint was already committed before this inner rollback, flush its RELEASE first so
        // PostgreSQL reports 3B001 on ROLLBACK TO just as eager RELEASE would.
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

    internal void ConfirmDispatched(DeferredCheckpoint[] saves)
    {
        foreach (var save in saves)
        {
            save.MarkSent();
        }

        _pending.Clear();
    }

    public void Clear() => _pending.Clear();

    private bool HasOlderPendingRelease(int sequence) =>
        _pending.Exists(x => x.Kind == PendingKind.Release && x.Checkpoint.Sequence < sequence);

    private int FindUnsentSave(DeferredCheckpoint checkpoint) =>
        _pending.FindIndex(x =>
            x.Kind == PendingKind.Save && ReferenceEquals(x.Checkpoint, checkpoint)
        );

    private void MarkSupersededAfter(int index)
    {
        for (var i = index + 1; i < _pending.Count; i++)
        {
            if (_pending[i].Kind == PendingKind.Save)
            {
                _pending[i].Checkpoint.MarkSuperseded();
            }
        }
    }

    private void RemoveNestedAfter(int sequence)
    {
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Checkpoint.Sequence > sequence)
            {
                if (_pending[i].Kind == PendingKind.Save)
                {
                    _pending[i].Checkpoint.MarkSuperseded();
                }

                _pending.RemoveAt(i);
            }
        }
    }

    private enum PendingKind
    {
        Save,
        Release,
    }

    private readonly record struct PendingStep(PendingKind Kind, DeferredCheckpoint Checkpoint);
}
