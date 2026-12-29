using System.Collections.Generic;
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
    private readonly List<PendingStep> _pending = [];

    private int _nextSequence;

    public Savepoint Create(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        var savepoint = Savepoint.Deferred(connection, transaction, ++_nextSequence);
        _pending.Add(new PendingStep(PendingKind.Save, savepoint));

        return savepoint;
    }

    public void QueueRelease(Savepoint savepoint)
    {
        savepoint.MarkEnded();

        if (!savepoint.IsSent)
        {
            var index = FindUnsentSave(savepoint);

            if (index >= 0)
            {
                MarkSupersededAfter(index);
                _pending.RemoveRange(index, _pending.Count - index);
            }

            return;
        }

        // In PostgreSQL, releasing an outer savepoint automatically destroys every savepoint created after it.
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Savepoint.Sequence > savepoint.Sequence)
            {
                if (_pending[i].Kind == PendingKind.Save)
                {
                    _pending[i].Savepoint.MarkSuperseded();
                }

                _pending.RemoveAt(i);
            }
        }

        _pending.Add(new PendingStep(PendingKind.Release, savepoint));
    }

    public IReadOnlyList<string> TakeForRollback(Savepoint savepoint, out bool needsServerRollback)
    {
        var wasSent = savepoint.IsSent;
        var wasSuperseded = savepoint.IsSuperseded;
        savepoint.MarkEnded();

        if (!wasSent && !wasSuperseded)
        {
            var index = FindUnsentSave(savepoint);

            if (index >= 0)
            {
                _pending.RemoveRange(index, _pending.Count - index);
            }

            needsServerRollback = false;

            return [];
        }

        // Drop pending work nested inside or at this savepoint; rolling back destroys it on the server anyway.
        _pending.RemoveAll(x => x.Savepoint.Sequence >= savepoint.Sequence);
        needsServerRollback = true;

        // If an older outer savepoint was already committed before this inner rollback, flush its RELEASE first so
        // PostgreSQL reports 3B001 on ROLLBACK TO just as eager RELEASE would.
        return TakeForStatement();
    }

    public IReadOnlyList<string> TakeForStatement()
    {
        if (_pending.Count == 0)
        {
            return [];
        }

        var commands = new string[_pending.Count];

        for (var i = 0; i < _pending.Count; i++)
        {
            var step = _pending[i];

            if (step.Kind == PendingKind.Save)
            {
                step.Savepoint.MarkSent();
                commands[i] = "SAVEPOINT " + step.Savepoint.Name.Value;
            }
            else
            {
                commands[i] = "RELEASE SAVEPOINT " + step.Savepoint.Name.Value;
            }
        }

        _pending.Clear();

        return commands;
    }

    public void Clear() => _pending.Clear();

    private int FindUnsentSave(Savepoint savepoint) =>
        _pending.FindIndex(x =>
            x.Kind == PendingKind.Save && ReferenceEquals(x.Savepoint, savepoint)
        );

    private void MarkSupersededAfter(int index)
    {
        for (var i = index + 1; i < _pending.Count; i++)
        {
            if (_pending[i].Kind == PendingKind.Save)
            {
                _pending[i].Savepoint.MarkSuperseded();
            }
        }
    }

    private enum PendingKind
    {
        Save,
        Release,
    }

    private readonly record struct PendingStep(PendingKind Kind, Savepoint Savepoint);
}
