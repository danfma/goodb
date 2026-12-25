using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The lock of the database for as long as a run of migrations, held by a session of its own that begins no
/// transaction. It is asked for again and again instead of waited for: a statement that waits holds a snapshot, which
/// <c>CREATE INDEX CONCURRENTLY</c> in the run that holds the lock waits for, and neither would end.
/// </summary>
internal sealed class DatabaseLock : IAsyncDisposable
{
    // "goodb" in ASCII, the key that the providers lock a transaction with for a change of schema.
    private const string Key = "444234163298";

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    private DatabaseLock(IDbSession session) => Session = session;

    /// <summary>The session that holds the lock, which reads may use.</summary>
    public IDbSession Session { get; }

    public static async ValueTask<DatabaseLock> TakeAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    )
    {
        var session = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            while (!await TryAsync(session, cancellationToken).ConfigureAwait(false))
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

    // A pooled connection keeps the lock until it is used again, so it is given up by hand.
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Session
                .ExecuteAsync(new PreparedStatement($"SELECT pg_advisory_unlock({Key})"))
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // A connection that is broken has given the lock up.
        }
        finally
        {
            await Session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async ValueTask<bool> TryAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var statement = new PreparedStatement($"SELECT pg_try_advisory_lock({Key})");
        var taken = false;

        var answer = session.QueryAsync(
            statement,
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        await foreach (var row in answer.ConfigureAwait(false))
        {
            taken = row;
        }

        return taken;
    }
}
