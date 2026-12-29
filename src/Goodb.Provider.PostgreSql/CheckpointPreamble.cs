using Npgsql;

namespace Goodb.Provider.PostgreSql;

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
