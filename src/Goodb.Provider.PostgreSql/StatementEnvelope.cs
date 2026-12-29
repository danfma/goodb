using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql.Io;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// One statement, or the several of a batch (053), with what has to go around them: the values of the session (041)
/// and the question of the role (065), each once and in front of the first statement. All go in one round trip, and in
/// one transaction: the explicit one, or that which the batch is by itself, which lasts until its rows have been read.
/// So the values end with it, on a pooled connection too, and no state is left that a cancelled or failed call could
/// get wrong. A role that is not let through fails the question, and none of the statements runs.
/// </summary>
internal sealed class StatementEnvelope : IAsyncDisposable
{
    private readonly NpgsqlBatch _batch;
    private readonly List<NpgsqlBatchCommand> _statements = [];
    private readonly List<PreparedStatement> _prepared = [];
    private readonly NpgsqlBatchCommand? _settings;
    private readonly RoleGate? _gate;
    private readonly NpgsqlBatchCommand? _question;
    private readonly int _resultsBefore;

    /// <summary>Makes the batch; nothing is sent.</summary>
    /// <param name="statements">The statements, in the order they run.</param>
    /// <param name="settings">The values of the session, or none.</param>
    /// <param name="gate">The question of the role, or null when the session holds every value.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction that the connection is in, if any.</param>
    public StatementEnvelope(
        IReadOnlyList<AdmittedStatement> statements,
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
            _settings = CommandOf(settings);
            _batch.BatchCommands.Add(_settings);
        }

        _question = gate?.AddQuestion(_batch);

        foreach (var statement in statements)
        {
            var command = new NpgsqlBatchCommand(statement.Prepared.Sql);

            statement.Prepared.BindParameters?.Invoke(
                new PostgreSqlParameterWriter(command.Parameters)
            );

            _batch.BatchCommands.Add(command);
            _statements.Add(command);
            _prepared.Add(statement.Prepared);
        }

        gate?.AddAfter(_batch);
    }

    /// <summary>Lets the batch take as long as it needs: only the token ends it.</summary>
    public void WaitWithoutLimit() => _batch.Timeout = 0;

    /// <summary>
    /// The statement of the batch that failed, or null when a setup command failed or every statement completed.
    /// </summary>
    public PreparedStatement? FailingStatement()
    {
        if (
            _settings is { StatementType: StatementType.Unknown }
            || _question is { StatementType: StatementType.Unknown }
        )
        {
            return null;
        }

        for (var i = 0; i < _statements.Count; i++)
        {
            if (_statements[i].StatementType == StatementType.Unknown)
            {
                return _prepared[i];
            }
        }

        return null;
    }

    /// <summary>Runs the only statement and gives the rows that it alone changed.</summary>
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

        return (int)_statements.Single().RecordsAffected;
    }

    /// <summary>Runs the statements and answers each.</summary>
    /// <param name="answers">What is answered, in the order of the statements.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">The role is not let through.</exception>
    public async ValueTask AnswerAsync(
        IReadOnlyList<BatchedStatement> answers,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await new PostgreSqlBatchAnswers(_batch, _statements, _resultsBefore, answers)
                .ReadAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PostgresException x) when (RefusalOf(x) is { } refusal)
        {
            await UndoAsync().ConfigureAwait(false);
            throw refusal;
        }
    }

    /// <summary>Runs the only statement and gives a reader that stands before its first row.</summary>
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

    // Once the server has completed the question, a failure is of what comes after it, whatever its message says. The
    // failure itself does not tell which command it is of: Npgsql 10 says that only when the connection string asks.
    private InvalidOperationException? RefusalOf(PostgresException failure) =>
        _question is { StatementType: StatementType.Unknown } ? _gate!.RefusalOf(failure) : null;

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
