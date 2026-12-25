using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>A commit, or a record without a transaction, that the server did not answer.</summary>
/// <param name="Failure">What the client got instead.</param>
/// <param name="Ran">The statements that ran and stay, of a migration without a transaction.</param>
internal sealed record Unanswered(DbException Failure, IReadOnlyList<ChangeSql> Ran);

/// <summary>How one migration ended.</summary>
internal readonly record struct RunOutcome
{
    private RunOutcome(MigrationRefusal? refusal, Unanswered? lost)
    {
        Refusal = refusal;
        Lost = lost;
    }

    public static RunOutcome Applied => default;

    /// <summary>Why it was not applied, or null.</summary>
    public MigrationRefusal? Refusal { get; }

    /// <summary>What left unsaid whether it was applied, or null.</summary>
    public Unanswered? Lost { get; }

    public static RunOutcome Refused(MigrationRefusal refusal) => new(refusal, null);

    public static RunOutcome NotAnswered(DbException failure, IReadOnlyList<ChangeSql> ran) =>
        new(null, new Unanswered(failure, ran));
}

/// <summary>Runs one migration on the session that holds the lock of the database, and records it.</summary>
internal sealed class MigrationRun(
    DatabaseLock held,
    HistoryTable history,
    PreparedMigration migration,
    IReadOnlyList<string> applied,
    string toolVersion
)
{
    private const string ReadStringsAsStandard = "standard_conforming_strings = on";

    private const string LockGivenUp =
        "The run no longer holds the lock of the database: a migration before it gave it up, as with "
        + "pg_advisory_unlock_all(). Run apply again.";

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
                : MigrationRefusal.NotApplied(migration, LockGivenUp, applied);
        }
        catch (DbException failure)
        {
            return MigrationRefusal.Failed(migration, null, failure, [], applied);
        }
    }

    // The record goes first: whoever records the same migration meanwhile, as a script, fails before it changes
    // anything.
    private async ValueTask<RunOutcome> RunWholeAsync(CancellationToken cancellationToken)
    {
        var running = default(ChangeSql);
        await Session.BeginAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await ExecuteAsync("SET LOCAL " + ReadStringsAsStandard, cancellationToken)
                .ConfigureAwait(false);

            await history.CreateIfMissingAsync(Session, cancellationToken).ConfigureAwait(false);
            await RecordAsync(cancellationToken).ConfigureAwait(false);

            foreach (var statement in migration.Statements)
            {
                running = statement;

                await ExecuteAsync(statement, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (DbException failure)
        {
            await UndoAsync().ConfigureAwait(false);

            return RunOutcome.Refused(
                MigrationRefusal.Failed(migration, running, failure, [], applied)
            );
        }
        catch
        {
            await UndoAsync().ConfigureAwait(false);
            throw;
        }

        return await CommitAsync().ConfigureAwait(false);
    }

    // A commit that has begun is not cancelled: nobody could say what became of it.
    private async ValueTask<RunOutcome> CommitAsync()
    {
        try
        {
            await Session.CommitAsync(CancellationToken.None).ConfigureAwait(false);

            return RunOutcome.Applied;
        }
        catch (DbException failure) when (IsUnanswered(failure))
        {
            return RunOutcome.NotAnswered(failure, []);
        }
        catch (DbException failure)
        {
            await UndoAsync().ConfigureAwait(false);

            return RunOutcome.Refused(
                MigrationRefusal.Failed(migration, null, failure, [], applied)
            );
        }
    }

    private async ValueTask<RunOutcome> RunOneByOneAsync(CancellationToken cancellationToken)
    {
        var ran = new List<ChangeSql>();
        var running = default(ChangeSql);

        try
        {
            await ExecuteAsync("SET " + ReadStringsAsStandard, cancellationToken)
                .ConfigureAwait(false);

            await history.CreateIfMissingAsync(Session, cancellationToken).ConfigureAwait(false);

            foreach (var statement in migration.Statements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                running = statement;

                await ExecuteAsync(statement, cancellationToken).ConfigureAwait(false);
                ran.Add(statement);
                running = null;

                // Without the lock another run may be at this file, and nothing of a transaction would stop it.
                if (!await held.IsHeldAsync(cancellationToken).ConfigureAwait(false))
                {
                    return RunOutcome.Refused(
                        MigrationRefusal.GaveUpTheLock(migration, ran, applied)
                    );
                }
            }
        }
        catch (DbException failure)
        {
            return RunOutcome.Refused(
                MigrationRefusal.Failed(migration, running, failure, ran, applied)
            );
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
            return RunOutcome.Refused(
                MigrationRefusal.Failed(migration, null, failure, ran, applied)
            );
        }

        try
        {
            await RecordAsync(CancellationToken.None).ConfigureAwait(false);

            return RunOutcome.Applied;
        }
        catch (DbException failure) when (IsUnanswered(failure))
        {
            return RunOutcome.NotAnswered(failure, ran);
        }
        catch (DbException failure)
        {
            return RunOutcome.Refused(
                MigrationRefusal.Failed(migration, null, failure, ran, applied)
            );
        }
    }

    private ValueTask RecordAsync(CancellationToken cancellationToken) =>
        history.RecordAsync(Session, migration, RecordedBy.Apply, toolVersion, cancellationToken);

    private async ValueTask ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        await Session
            .ExecuteAsync(new PreparedStatement(sql), cancellationToken)
            .ConfigureAwait(false);

    private async ValueTask ExecuteAsync(
        ChangeSql statement,
        CancellationToken cancellationToken
    ) =>
        await Session
            .ExecuteAsync(VerbatimStatement.Of(statement.Sql), cancellationToken)
            .ConfigureAwait(false);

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

    /// <summary>
    /// No answer of the server, or one that says the connection ends (08, 57P): what was sent may have been done. Not
    /// 08P01, with which the server refuses a message and goes on, as it does a <c>$1</c> that is given no value.
    /// </summary>
    public static bool IsUnanswered(DbException failure) =>
        failure.SqlState is not { } state
        || (state.StartsWith("08", StringComparison.Ordinal) && state != "08P01")
        || state.StartsWith("57P", StringComparison.Ordinal);
}
