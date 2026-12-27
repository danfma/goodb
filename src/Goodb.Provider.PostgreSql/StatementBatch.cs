using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql.Io;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// A statement with what has to go in front of it: the values of the session (041) and the question of the role (065).
/// They go in one round trip, and in one transaction: the explicit one, or that which the batch is by itself, which
/// lasts until its rows have been read. So the values end with it, on a pooled connection too, and no state is left
/// that a cancelled or failed call could get wrong.
/// </summary>
internal sealed class StatementBatch : IAsyncDisposable
{
    private readonly NpgsqlBatch _batch;
    private readonly NpgsqlBatchCommand _own;
    private readonly RoleGate? _gate;
    private readonly int _resultsBefore;

    /// <summary>Makes the batch; nothing is sent.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="settings">The values of the session, or none.</param>
    /// <param name="gate">The question of the role, or null when the session holds every value.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction that the connection is in, if any.</param>
    public StatementBatch(
        PreparedStatement statement,
        IReadOnlyList<SessionSetting> settings,
        RoleGate? gate,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction
    )
    {
        _batch = connection.CreateBatch();
        _batch.Transaction = transaction;
        _gate = gate;
        _resultsBefore = (settings.Count == 0 ? 0 : 1) + (gate is null ? 0 : RoleGate.Results);

        gate?.AddBefore(_batch);

        if (settings.Count > 0)
        {
            _batch.BatchCommands.Add(CommandOf(settings));
        }

        gate?.AddQuestion(_batch);

        _own = new NpgsqlBatchCommand(statement.Sql);
        statement.BindParameters?.Invoke(new PostgreSqlParameterWriter(_own.Parameters));

        _batch.BatchCommands.Add(_own);
        gate?.AddAfter(_batch);
    }

    /// <summary>Lets the batch take as long as it needs: only the token ends it.</summary>
    public void WaitWithoutLimit() => _batch.Timeout = 0;

    /// <summary>Runs the statement and gives the rows that it alone changed.</summary>
    /// <exception cref="InvalidOperationException">The role is not let through.</exception>
    public async ValueTask<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException x) when (RefusalOf(x) is { } refusal)
        {
            await UndoAsync().ConfigureAwait(false);
            throw refusal;
        }

        return (int)_own.RecordsAffected;
    }

    /// <summary>Runs the statement and gives a reader that stands before its first row.</summary>
    /// <exception cref="InvalidOperationException">The role is not let through.</exception>
    public async Task<NpgsqlDataReader> OpenReaderAsync(CancellationToken cancellationToken)
    {
        try
        {
            var reader = await _batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            return await SkipToRowsAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException x) when (RefusalOf(x) is { } refusal)
        {
            await UndoAsync().ConfigureAwait(false);
            throw refusal;
        }
    }

    public ValueTask DisposeAsync() => _batch.DisposeAsync();

    // A failure of what goes in front, or of the statement when its result is reached, leaves no reader behind: the
    // connection takes nothing, a rollback to a savepoint included, while one is open.
    private async ValueTask<NpgsqlDataReader> SkipToRowsAsync(
        NpgsqlDataReader reader,
        CancellationToken cancellationToken
    )
    {
        try
        {
            for (var i = 0; i < _resultsBefore; i++)
            {
                await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            }

            return reader;
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // A failure of the statement itself is no refusal, whatever its message says.
    private InvalidOperationException? RefusalOf(PostgresException failure) =>
        failure.BatchCommand == _own ? null : _gate?.RefusalOf(failure);

    private ValueTask UndoAsync() =>
        _gate?.UndoAsync(_batch.Connection!, _batch.Transaction) ?? ValueTask.CompletedTask;

    private static NpgsqlBatchCommand CommandOf(IReadOnlyList<SessionSetting> settings)
    {
        var calls = Enumerable
            .Range(0, settings.Count)
            .Select(x => $"set_config(${(2 * x) + 1}, ${(2 * x) + 2}, true)");

        var command = new NpgsqlBatchCommand("SELECT " + string.Join(", ", calls));

        foreach (var setting in settings)
        {
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Name });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Value });
        }

        return command;
    }
}
