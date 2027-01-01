using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// What the database is asked in the batch of a statement, or of the statements that go together (053), in front of
/// them, so that it costs no round trip: whether its policies hold the role (041), whether the values of the session are
/// those that the application set (067), and whether a role without values is let through (065). An answer that is no
/// fails the batch, and no statement is run.
/// </summary>
/// <remarks>
/// In a transaction over the connection of the application a savepoint stands around the questions, so that a refusal
/// leaves it as it was. It is released before the first statement: a statement that writes inside a savepoint would take
/// an id of its own from the transaction, of which PostgreSQL slows down past 64.
/// </remarks>
/// <param name="policies">The tables and views to ask about, or null.</param>
/// <param name="values">The values to compare, or null.</param>
/// <param name="gate">The question of the role, or null when the session holds every value.</param>
/// <param name="setsSavepoint">Whether the connection is of the application, and in a transaction.</param>
internal sealed class SessionQuestions(
    PolicyQuestions? policies,
    AppliedSettings? values,
    RoleGate? gate,
    bool setsSavepoint
)
{
    // One name serves: it is made and released in one batch, and a session runs one at a time.
    private const string Savepoint = "goodb_ask";

    // The class of the errors of data.
    private const string DataException = "22";

    private NpgsqlBatchCommand? _savepoint;
    private NpgsqlBatchCommand? _values;
    private NpgsqlBatchCommand? _gate;

    /// <summary>The results that the batch gives in front of the first statement for the questions.</summary>
    public int Results =>
        (policies?.Count ?? 0) + (values is null ? 0 : 1) + (gate is null ? 0 : 1);

    /// <summary>Whether the server answered yes to every question, so that a failure is of what comes after them.</summary>
    public bool AreAnswered =>
        policies is not { AreAnswered: false } && !IsOpen(_values) && !IsOpen(_gate);

    /// <summary>Puts the questions into the batch, in the order in which they would be asked alone.</summary>
    public void AddTo(NpgsqlBatch batch)
    {
        if (setsSavepoint)
        {
            _savepoint = new NpgsqlBatchCommand("SAVEPOINT " + Savepoint);
            batch.BatchCommands.Add(_savepoint);
        }

        policies?.AddTo(batch);
        _values = values?.AddTo(batch);
        _gate = gate?.AddTo(batch);

        if (setsSavepoint)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("RELEASE SAVEPOINT " + Savepoint));
        }
    }

    /// <summary>Keeps what was found to be held, also when what came after it failed.</summary>
    public void KeepAnswers() => policies?.KeepAnswers();

    /// <summary>
    /// Throws the refusal that a batch which failed before the questions were answered is, with the transaction as it was
    /// before. What is said of policies and values is asked again alone, which finds the same and can say it in full.
    /// Returns when the failure is no refusal, as that of a time limit, and is to be thrown as it is. The transaction has
    /// then failed, as after any statement, unless the questions were asked again and nothing was found.
    /// </summary>
    /// <exception cref="InvalidOperationException">An answer was no.</exception>
    /// <exception cref="PostgresException">A question failed, as it does when it is asked alone.</exception>
    public async ValueTask ThrowRefusalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        PostgresException failure,
        CancellationToken cancellationToken
    )
    {
        // Without its savepoint nothing was asked, as in a transaction that had failed before. One of the same name may
        // be left from a call that was cancelled, and is not to be gone back to.
        if (IsOpen(_savepoint) || !IsOfData(failure))
        {
            return;
        }

        if (policies is not { AreAnswered: false } && !IsOpen(_values))
        {
            if (gate?.RefusalOf(failure) is { } refusal)
            {
                await UndoAsync(connection, transaction).ConfigureAwait(false);

                throw refusal;
            }

            return;
        }

        KeepAnswers();
        await UndoAsync(connection, transaction).ConfigureAwait(false);

        if (policies is not null)
        {
            await policies
                .EnsureHeldAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
        }

        if (values is not null)
        {
            await values
                .EnsureAppliedAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
        }

        if (PolicyQuestions.IsRefusal(failure) || AppliedSettings.IsRefusal(failure))
        {
            throw new InvalidOperationException(
                "The database refused the role or the values of the session in front of the statement, and found "
                    + "nothing wrong when it was asked again: somebody changed a policy, a view or a role between the "
                    + "two. The statement was not run. Run it again."
            );
        }
    }

    // Not with the token of the call: a transaction left failed would lose what the caller wrote before.
    private async ValueTask UndoAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        if (!setsSavepoint)
        {
            return;
        }

        await using var command = new NpgsqlCommand(
            $"ROLLBACK TO SAVEPOINT {Savepoint}; RELEASE SAVEPOINT {Savepoint}",
            connection,
            transaction
        );

        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    // That of a marker, or of a value that the encoding of the database cannot hold, which is then another one.
    private static bool IsOfData(PostgresException failure) =>
        failure.SqlState.StartsWith(DataException, StringComparison.Ordinal);

    // The driver says what a command was once the server has completed it. The failure itself does not tell which command
    // it is of: Npgsql 10 says that only when the connection string asks.
    private static bool IsOpen(NpgsqlBatchCommand? command) =>
        command is { StatementType: StatementType.Unknown };
}
