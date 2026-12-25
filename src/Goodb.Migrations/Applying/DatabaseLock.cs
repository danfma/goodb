using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes.PostgreSql;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The lock of the database for as long as a run of migrations, held by the session that runs them, so that losing the
/// lock with the session is losing the run. It is asked for again and again instead of waited for: a statement that
/// waits holds a snapshot, which <c>CREATE INDEX CONCURRENTLY</c> in the run that holds the lock waits for, and neither
/// would end.
/// </summary>
internal sealed class DatabaseLock : IAsyncDisposable
{
    // "goodb" in ASCII, the key that the providers lock a transaction with for a change of schema.
    private const string Key = "444234163298";

    private const string Release = "SELECT pg_advisory_unlock_all()";

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    private bool _isGivenUp;

    private DatabaseLock(IDbSession session) => Session = session;

    /// <summary>The session that holds the lock, which runs the migrations.</summary>
    public IDbSession Session { get; }

    /// <summary>Whether the session that runs it holds the lock, as a condition of SQL.</summary>
    public static string IsHeldHere { get; } =
        "EXISTS (SELECT 1 FROM pg_catalog.pg_locks WHERE locktype = 'advisory' AND granted "
        + "AND pid = pg_catalog.pg_backend_pid() AND objsubid = 1 "
        + "AND database = (SELECT oid FROM pg_catalog.pg_database WHERE datname = pg_catalog.current_database()) "
        + $"AND classid::bigint = ({Key} >> 32) AND objid::bigint = ({Key} & 4294967295))";

    /// <summary>
    /// What a script waits for the lock with. It ends its transaction between two asks, which leaves no snapshot for
    /// long.
    /// </summary>
    public static string WaitForIt { get; } =
        CatalogLookups.Block(
            $"BEGIN WHILE NOT pg_catalog.pg_try_advisory_lock({Key}) LOOP COMMIT; "
                + "PERFORM pg_catalog.pg_sleep(0.2); END LOOP; END"
        );

    public static string GiveItUp => $"SELECT pg_advisory_unlock({Key})";

    public static async ValueTask<DatabaseLock> TakeAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    )
    {
        var session = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            while (
                !await AnswerAsync(
                        session,
                        $"SELECT pg_try_advisory_lock({Key})",
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new DatabaseLock(session);
    }

    /// <summary>Whether the session still holds it: what ran on the session may have given it up.</summary>
    public ValueTask<bool> IsHeldAsync(CancellationToken cancellationToken) =>
        AnswerAsync(Session, "SELECT " + IsHeldHere, cancellationToken);

    /// <summary>Gives the session what a session that has run nothing has, but for the lock.</summary>
    public async ValueTask ResetAsync(CancellationToken cancellationToken)
    {
        foreach (var statement in SessionReset.Statements)
        {
            await Session
                .ExecuteAsync(new PreparedStatement(statement), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    // A pooled connection keeps the lock until it is used again, so it is given up by hand. All of the locks: a
    // migration may have taken others, or this one a second time. A second call does nothing.
    public async ValueTask DisposeAsync()
    {
        if (_isGivenUp)
        {
            return;
        }

        _isGivenUp = true;

        try
        {
            await IgnoreBrokenAsync(ResetAsync(CancellationToken.None)).ConfigureAwait(false);

            // Apart from the reset, which may fail on a connection that lives: the lock is given up all the same.
            await IgnoreBrokenAsync(ReleaseAsync()).ConfigureAwait(false);
        }
        finally
        {
            await Session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask ReleaseAsync() =>
        await Session.ExecuteAsync(new PreparedStatement(Release)).ConfigureAwait(false);

    // A connection that is broken has given the lock up.
    private static async ValueTask IgnoreBrokenAsync(ValueTask cleaning)
    {
        try
        {
            await cleaning.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // Nothing to clean on it.
        }
    }

    private static async ValueTask<bool> AnswerAsync(
        IDbSession session,
        string question,
        CancellationToken cancellationToken
    )
    {
        var answer = session.QueryAsync(
            new PreparedStatement(question),
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        var given = false;

        await foreach (var row in answer.ConfigureAwait(false))
        {
            given = row;
        }

        return given;
    }
}
