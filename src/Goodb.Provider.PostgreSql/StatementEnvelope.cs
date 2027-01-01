using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql.Io;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// One statement, or the several of a batch (053), with what has to go around them: the values of the session (041)
/// and what the database is asked (<see cref="SessionQuestions"/>), each once and in front of the first statement. All go
/// in one round trip, and in one transaction: the explicit one, or that which the batch is by itself, which lasts until its
/// rows have been read. So the values end with it, on a pooled connection too, and no state is left that a cancelled or
/// failed call could get wrong. An answer that is no fails the batch, and none of the statements runs.
/// </summary>
internal sealed class StatementEnvelope : IAsyncDisposable
{
    private readonly NpgsqlBatch _batch;
    private readonly AdmittedStatement[] _admitted;
    private readonly NpgsqlBatchCommand[] _statements;
    private readonly NpgsqlBatchCommand? _settings;
    private readonly SessionQuestions? _questions;
    private readonly int _resultsBefore;

    /// <summary>Makes the batch; nothing is sent.</summary>
    /// <param name="statements">The statements, in the order they run.</param>
    /// <param name="settings">The values of the session, or none.</param>
    /// <param name="questions">What the database is asked with the statements, or null.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction that the connection is in, if any.</param>
    public StatementEnvelope(
        AdmittedStatement[] statements,
        IReadOnlyList<SessionSetting> settings,
        SessionQuestions? questions,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction
    )
    {
        _batch = connection.CreateBatch();
        _batch.Transaction = transaction;
        _admitted = statements;
        _statements = new NpgsqlBatchCommand[statements.Length];
        _questions = questions;
        _resultsBefore = (settings.Count == 0 ? 0 : 1) + (questions?.Results ?? 0);

        if (settings.Count > 0)
        {
            _settings = CommandOf(settings);
            _batch.BatchCommands.Add(_settings);
        }

        questions?.AddTo(_batch);

        for (var i = 0; i < statements.Length; i++)
        {
            var prepared = statements[i].Prepared;
            var command = new NpgsqlBatchCommand(prepared.Sql);

            prepared.BindParameters?.Invoke(new PostgreSqlParameterWriter(command.Parameters));

            _batch.BatchCommands.Add(command);
            _statements[i] = command;
        }
    }

    /// <summary>Lets the batch take as long as it needs: only the token ends it.</summary>
    public void WaitWithoutLimit() => _batch.Timeout = 0;

    /// <summary>
    /// The statement of the batch that failed, or null when a setup command failed or every statement completed.
    /// </summary>
    public SqlStatement? FailingStatement()
    {
        if (
            _settings is { StatementType: StatementType.Unknown }
            || _questions is { AreAnswered: false }
        )
        {
            return null;
        }

        for (var i = 0; i < _statements.Length; i++)
        {
            if (_statements[i].StatementType == StatementType.Unknown)
            {
                return _admitted[i].Prepared;
            }
        }

        return null;
    }

    /// <summary>Runs the only statement and gives the rows that it alone changed.</summary>
    /// <exception cref="InvalidOperationException">The database answered no.</exception>
    public async ValueTask<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException x) when (_questions is { AreAnswered: false })
        {
            await ThrowRefusalAsync(x, cancellationToken).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _questions?.KeepAnswers();
        }

        return ChangedRows.Of(_statements.Single());
    }

    /// <summary>Runs the statements and answers each.</summary>
    /// <param name="answers">What is answered, in the order of the statements.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">The database answered no.</exception>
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
        catch (PostgresException x) when (_questions is { AreAnswered: false })
        {
            await ThrowRefusalAsync(x, cancellationToken).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _questions?.KeepAnswers();
        }
    }

    /// <summary>Runs the only statement and gives a reader that stands before its first row.</summary>
    /// <exception cref="InvalidOperationException">The database answered no.</exception>
    public async Task<NpgsqlDataReader> OpenReaderAsync(CancellationToken cancellationToken)
    {
        try
        {
            var reader = await _batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            return await SkipToRowsAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException x) when (_questions is { AreAnswered: false })
        {
            await ThrowRefusalAsync(x, cancellationToken).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _questions?.KeepAnswers();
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

    private ValueTask ThrowRefusalAsync(
        PostgresException failure,
        CancellationToken cancellationToken
    ) =>
        _questions!.ThrowRefusalAsync(
            _batch.Connection!,
            _batch.Transaction,
            failure,
            cancellationToken
        );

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
