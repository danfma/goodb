using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>How one migration ended: applied when it has neither.</summary>
/// <param name="Refusal">Why it was not applied.</param>
/// <param name="Unanswered">The failure that left unsaid whether it was.</param>
internal readonly record struct RunOutcome(MigrationRefusal? Refusal, DbException? Unanswered);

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
            return new RunOutcome(refusal, null);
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

            var refusal = MigrationRefusal.Failed(migration, running, failure, [], applied);

            return new RunOutcome(refusal, null);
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

            return default;
        }
        catch (DbException failure) when (IsUnanswered(failure))
        {
            return new RunOutcome(null, failure);
        }
        catch (DbException failure)
        {
            await UndoAsync().ConfigureAwait(false);

            var refusal = MigrationRefusal.Failed(migration, null, failure, [], applied);

            return new RunOutcome(refusal, null);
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
            }
        }
        catch (DbException failure)
        {
            var refusal = MigrationRefusal.Failed(migration, running, failure, ran, applied);

            return new RunOutcome(refusal, null);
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
            await RecordAsync(CancellationToken.None).ConfigureAwait(false);

            return default;
        }
        catch (DbException failure) when (IsUnanswered(failure))
        {
            return new RunOutcome(null, failure);
        }
        catch (DbException failure)
        {
            var refusal = MigrationRefusal.Failed(migration, null, failure, ran, applied);

            return new RunOutcome(refusal, null);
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

    // No answer of the server, or one that says the connection ends (08, 57P): the commit may have been written.
    private static bool IsUnanswered(DbException failure) =>
        failure.SqlState is not { } state
        || state.StartsWith("08", StringComparison.Ordinal)
        || state.StartsWith("57P", StringComparison.Ordinal);
}
