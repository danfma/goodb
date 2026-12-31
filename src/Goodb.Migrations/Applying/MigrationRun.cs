using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>A commit, or a record without a transaction, that the server did not answer.</summary>
/// <param name="Failure">What the client got instead.</param>
/// <param name="Ran">The statements that ran and stay, of a migration without a transaction.</param>
internal sealed record Unanswered(DbException Failure, IReadOnlyList<ChangeSql> Ran);

/// <summary>How one migration ended.</summary>
internal sealed record RunOutcome
{
    private RunOutcome(MigrationRefusal? refusal, Unanswered? lost)
    {
        Refusal = refusal;
        Lost = lost;
    }

    /// <summary>The rows of its data statements, in their order.</summary>
    public IReadOnlyList<AffectedRows> Rows { get; private init; } = [];

    /// <summary>Why it was not applied, or null.</summary>
    public MigrationRefusal? Refusal { get; }

    /// <summary>What left unsaid whether it was applied, or null.</summary>
    public Unanswered? Lost { get; }

    public static RunOutcome Applied(IReadOnlyList<AffectedRows> rows) =>
        new(null, null) { Rows = rows };

    public static RunOutcome Refused(MigrationRefusal refusal) => new(refusal, null);

    public static RunOutcome NotAnswered(
        DbException failure,
        IReadOnlyList<ChangeSql> ran,
        IReadOnlyList<AffectedRows> rows
    ) => new(null, new Unanswered(failure, ran)) { Rows = rows };
}

/// <summary>Runs one migration on the session that holds the lock of the database, and records it.</summary>
internal sealed class MigrationRun(
    IRunLock held,
    IHistoryRecords history,
    IStatementExecution statements,
    PreparedMigration migration,
    IReadOnlyList<string> applied,
    string toolVersion
)
{
    private IDbSession Session => held.Session;

    public async ValueTask<RunOutcome> RunAsync(CancellationToken cancellationToken)
    {
        var refusal = await PrepareAsync(cancellationToken).ConfigureAwait(false);

        if (refusal is not null)
        {
            return RunOutcome.Refused(refusal);
        }

        return migration.RunsInTransaction
            ? await RunWholeAsync(cancellationToken).ConfigureAwait(false)
            : await RunOneByOneAsync(cancellationToken).ConfigureAwait(false);
    }

    // A clean session, and the lock still on it.
    private async ValueTask<MigrationRefusal?> PrepareAsync(CancellationToken cancellationToken)
    {
        try
        {
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            return await held.IsHeldAsync(cancellationToken).ConfigureAwait(false)
                ? null
                : MigrationRefusal.NotApplied(
                    migration,
                    "The run no longer holds the lock of the database: a migration before it gave it up, as with "
                        + $"{held.ExampleOfGivingUp}. Run apply again. {held.OtherCausesOfLoss}",
                    applied
                );
        }
        catch (DbException failure)
        {
            return Failed(null, failure, []);
        }
    }

    // The record goes first: whoever records the same migration meanwhile, as a script, fails before it changes
    // anything.
    private async ValueTask<RunOutcome> RunWholeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await statements
                .BeforeTransactionAsync(Session, cancellationToken)
                .ConfigureAwait(false);

            return await RunInTransactionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            return RunOutcome.Refused(Failed(null, failure, []));
        }
        finally
        {
            await RestoreAsync().ConfigureAwait(false);
        }
    }

    // A session that cannot be given back is cleaned before the next migration, or fails there.
    private async ValueTask RestoreAsync()
    {
        try
        {
            await statements.AfterTransactionAsync(Session).ConfigureAwait(false);
        }
        catch (DbException)
        {
            // What became of the migration is said, not this.
        }
    }

    private async ValueTask<RunOutcome> RunInTransactionAsync(CancellationToken cancellationToken)
    {
        var running = default(ChangeSql);
        var ran = new List<string>();
        var rows = new List<AffectedRows>();
        var isRewritten = false;
        await Session.BeginAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await statements
                .PrepareSessionAsync(Session, forTransactionOnly: true, cancellationToken)
                .ConfigureAwait(false);

            await history.CreateIfMissingAsync(Session, cancellationToken).ConfigureAwait(false);
            await RecordAsync(cancellationToken).ConfigureAwait(false);

            foreach (var statement in migration.Statements)
            {
                running = statement;

                var execution = await statements
                    .ExecuteAsync(Session, statement, cancellationToken)
                    .ConfigureAwait(false);

                var said = execution.Rewritten;
                isRewritten |= said is not null;

                // Nothing ran for a constraint that is removed if it is there, and is not.
                if (said != string.Empty)
                {
                    ran.Add(said is null ? statement.Terminated : said + ";");
                }

                if (execution.Rows is { } count)
                {
                    rows.Add(new AffectedRows(statement.Source, count));
                }
            }

            running = null;

            await statements.BeforeCommitAsync(Session, cancellationToken).ConfigureAwait(false);

            if (isRewritten)
            {
                await history
                    .RewriteSqlAsync(
                        Session,
                        migration.File.Name.Value,
                        string.Join('\n', ran),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (StatementRefusedException refused)
        {
            await UndoAsync().ConfigureAwait(false);

            return RunOutcome.Refused(
                MigrationRefusal.Refused(migration, running, refused, applied)
            );
        }
        catch (DbException failure)
        {
            await UndoAsync().ConfigureAwait(false);

            return RunOutcome.Refused(Failed(running, failure, []));
        }
        catch
        {
            await UndoAsync().ConfigureAwait(false);
            throw;
        }

        return await CommitAsync(rows).ConfigureAwait(false);
    }

    // A commit that has begun is not cancelled: nobody could say what became of it.
    private async ValueTask<RunOutcome> CommitAsync(IReadOnlyList<AffectedRows> rows)
    {
        try
        {
            await Session.CommitAsync(CancellationToken.None).ConfigureAwait(false);

            return RunOutcome.Applied(rows);
        }
        catch (DbException failure) when (statements.IsUnanswered(failure))
        {
            return RunOutcome.NotAnswered(failure, [], rows);
        }
        catch (DbException failure)
        {
            await UndoAsync().ConfigureAwait(false);

            return RunOutcome.Refused(Failed(null, failure, []));
        }
    }

    private async ValueTask<RunOutcome> RunOneByOneAsync(CancellationToken cancellationToken)
    {
        var ran = new List<ChangeSql>();
        var running = default(ChangeSql);

        try
        {
            await statements
                .PrepareSessionAsync(Session, forTransactionOnly: false, cancellationToken)
                .ConfigureAwait(false);

            var refusal = await RefusalByAsync(migration.FirstQuestion, ran, cancellationToken)
                .ConfigureAwait(false);

            if (refusal is not null)
            {
                return RunOutcome.Refused(refusal);
            }

            await history.CreateIfMissingAsync(Session, cancellationToken).ConfigureAwait(false);

            foreach (var statement in migration.Statements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                running = statement;

                await statements
                    .ExecuteAsync(Session, statement, cancellationToken)
                    .ConfigureAwait(false);

                ran.Add(statement);
                running = null;

                // Without the lock another run may be at this file, and nothing of a transaction would stop it.
                if (!await held.IsHeldAsync(cancellationToken).ConfigureAwait(false))
                {
                    return RunOutcome.Refused(
                        MigrationRefusal.GaveUpTheLock(
                            migration,
                            held.OtherCausesOfLoss,
                            ran,
                            applied
                        )
                    );
                }
            }
        }
        catch (DbException failure)
        {
            return RunOutcome.Refused(Failed(running, failure, ran));
        }
        catch (OperationCanceledException cancellation)
        {
            throw new MigrationCanceledException(migration, ran, running, cancellation);
        }

        return await RecordAfterAsync(ran).ConfigureAwait(false);
    }

    // Every statement ran, so the record is not cancelled either.
    private async ValueTask<RunOutcome> RecordAfterAsync(IReadOnlyList<ChangeSql> ran)
    {
        try
        {
            // The record is written by who began the run, whatever the file set in the session.
            await held.ResetAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            // The record was not sent, so it is known not to be there.
            return RunOutcome.Refused(Failed(null, failure, ran));
        }

        // What is not as it has to be keeps the migration from being recorded, though its statements stay.
        var refusal = await RefusalByAsync(migration.LastQuestion, ran, CancellationToken.None)
            .ConfigureAwait(false);

        if (refusal is not null)
        {
            return RunOutcome.Refused(refusal);
        }

        try
        {
            await RecordAsync(CancellationToken.None).ConfigureAwait(false);

            // It has no data statement, which needs a transaction (ORM247).
            return RunOutcome.Applied([]);
        }
        catch (DbException failure) when (statements.IsUnanswered(failure))
        {
            return RunOutcome.NotAnswered(failure, ran, []);
        }
        catch (DbException failure)
        {
            return RunOutcome.Refused(Failed(null, failure, ran));
        }
    }

    // Why the migration does not go on, or null. The question changes nothing.
    private async ValueTask<MigrationRefusal?> RefusalByAsync(
        ChangeSql? question,
        IReadOnlyList<ChangeSql> ran,
        CancellationToken cancellationToken
    )
    {
        if (question is null)
        {
            return null;
        }

        try
        {
            await statements
                .ExecuteAsync(Session, question, cancellationToken)
                .ConfigureAwait(false);

            return null;
        }
        catch (DbException failure)
        {
            return Failed(question, failure, ran);
        }
    }

    private ValueTask RecordAsync(CancellationToken cancellationToken) =>
        history.RecordAsync(Session, migration, RecordedBy.Apply, toolVersion, cancellationToken);

    // Not with the token of the call, which may be what stopped it. A rollback that cannot be run, as on a broken
    // connection, is done by the server, and must not take the place of what failed.
    private async ValueTask UndoAsync()
    {
        try
        {
            await Session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // The transaction ends with the connection.
        }
    }

    private MigrationRefusal Failed(
        ChangeSql? statement,
        DbException failure,
        IReadOnlyList<ChangeSql> ran
    ) => MigrationRefusal.Failed(migration, statement, failure, statements, ran, applied);
}
