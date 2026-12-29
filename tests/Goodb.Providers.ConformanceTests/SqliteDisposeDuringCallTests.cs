using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A SQLite session disposed while one of its calls has not ended. A commit that waits is in
/// <see cref="SqliteLockTests"/>.
/// </summary>
[Arguments(false)]
[Arguments(true)]
public sealed class SqliteDisposeDuringCallTests(bool logged)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // Long enough for a disposal that does not wait to be done with.
    private static readonly TimeSpan Instant = TimeSpan.FromMilliseconds(500);

    public enum Waiting
    {
        Write,
        WriteThatReturnsRows,
        Begin,
    }

    private static PreparedStatement Restock => new("UPDATE \"catalog.widget\" SET quantity = 9");

    private static PreparedStatement Quantities => new("SELECT quantity FROM \"catalog.widget\"");

    // These wait between their attempts, so disposing the session gives them up.
    [Test]
    [Arguments(Waiting.Write)]
    [Arguments(Waiting.WriteThatReturnsRows)]
    [Arguments(Waiting.Begin)]
    public async Task Disposing_the_session_gives_up_the_call_that_waits_for_a_lock(Waiting waiting)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        var session = await database.DataSource.OpenAsync();

        await using (await HoldAsync(database, "BEGIN IMMEDIATE"))
        {
            var call = StartAsync(session, waiting);
            await Assert.That(call.IsCompleted).IsFalse();

            await session.DisposeAsync().AsTask().WaitAsync(Patience);
            await session.DisposeAsync().AsTask().WaitAsync(Patience);

            // The call that waits has not heard of the disposal yet, and is not what the next one has to be told.
            await Assert
                .That(async () => await session.CommitAsync())
                .Throws<ObjectDisposedException>();

            await Assert
                .That(async () => await session.BeginAsync())
                .Throws<ObjectDisposedException>();

            await Assert
                .That(async () => await call.WaitAsync(Patience))
                .Throws<ObjectDisposedException>();
        }

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
        await AssertNoLockIsLeftAsync(database);
    }

    // The driver waits for the lock of a read by itself, on the connection that the session holds meanwhile.
    [Test]
    public async Task Disposing_the_session_waits_for_the_first_step_of_a_query()
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        await database.SeedAsync(Guid.NewGuid());
        var session = await database.DataSource.OpenAsync();
        var holder = await HoldAsync(database, "BEGIN EXCLUSIVE");

        var rows = session
            .QueryAsync(new AdmittedStatement(Quantities), row => row.GetValue<int>(0))
            .GetAsyncEnumerator();

        var reading = await StartUntilItSleepsAsync(() => rows.MoveNextAsync().AsTask());
        var disposing = Task.Run(async () => await session.DisposeAsync());
        await Task.Delay(Instant);

        await Assert.That(disposing.IsCompleted).IsFalse();

        await holder.DisposeAsync();
        await disposing.WaitAsync(Patience);
        await AssertEndsAsync(reading);
        await rows.DisposeAsync();
        await AssertNoLockIsLeftAsync(database);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposing_the_session_while_a_later_row_is_read_leaves_no_lock(
        bool inTransaction
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        await database.SeedAsync(Guid.NewGuid());
        var session = await database.DataSource.OpenAsync();

        if (inTransaction)
        {
            await session.BeginAsync();
        }

        // The second row is counted to, which takes SQLite a while.
        var rows = session
            .QueryAsync(
                new AdmittedStatement(
                    new(
                        "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 20000000) "
                            + "SELECT i FROM n WHERE i = 1 OR i = 20000000"
                    )
                ),
                row => row.GetValue<int>(0)
            )
            .GetAsyncEnumerator();

        await Assert.That(await rows.MoveNextAsync()).IsTrue();
        var reading = Task.Run(async () => await rows.MoveNextAsync());
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        await session.DisposeAsync().AsTask().WaitAsync(Patience);

        await AssertEndsAsync(reading);
        await rows.DisposeAsync();
        await AssertNoLockIsLeftAsync(database);
    }

    // Disposing while a second thread reads later rows or closes the reader must never throw from DisposeAsync
    // (e.g. ObjectDisposedException on sqlite3_stmt) and must leave the connection closed with no lock behind.
    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposing_the_session_at_any_point_of_streaming_never_throws_and_leaves_no_lock(
        bool inTransaction
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        await database.SeedAsync(Guid.NewGuid());

        var query = new PreparedStatement(
            "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 50) SELECT i FROM n"
        );

        for (var time = 0; time < 500; time++)
        {
            var session = await database.DataSource.OpenAsync();

            if (inTransaction)
            {
                await session.BeginAsync();
            }

            var rows = session
                .QueryAsync(new AdmittedStatement(query), row => row.GetValue<int>(0))
                .GetAsyncEnumerator();

            await Assert.That(await rows.MoveNextAsync()).IsTrue();

            using var start = new ManualResetEventSlim();

            var reading = Task.Run(async () =>
            {
                start.Wait(Patience);

                try
                {
                    while (await rows.MoveNextAsync()) { }
                }
                finally
                {
                    await rows.DisposeAsync();
                }

                return true;
            });

            start.Set();
            Thread.SpinWait(Random.Shared.Next(5_000));
            await session.DisposeAsync().AsTask().WaitAsync(Patience);
            await AssertEndsAsync(reading);

            await Assert
                .That(async () => await session.ExecuteAsync(new AdmittedStatement(Quantities)))
                .Throws<ObjectDisposedException>();
        }

        await AssertNoLockIsLeftAsync(database);
    }

    // Same race on an application-owned connection: EndReaders and the streaming thread must not race on the reader
    // or command, and the caller's connection must remain open and usable afterwards.
    [Test]
    [NotInParallel]
    public async Task Disposing_a_callers_session_at_any_point_of_streaming_never_throws()
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        await database.SeedAsync(Guid.NewGuid());

        var query = new PreparedStatement(
            "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 50) SELECT i FROM n"
        );

        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();

        for (var time = 0; time < 300; time++)
        {
            var session = Goodb.Provider.Sqlite.GoodbSqlite.CreateSession(
                connection,
                transaction: null,
                RecordedLog.SqliteWhen(logged)
            );

            var rows = session
                .QueryAsync(new CompiledQuery<int>(query, static row => row.GetValue<int>(0)))
                .GetAsyncEnumerator();

            await Assert.That(await rows.MoveNextAsync()).IsTrue();

            using var start = new ManualResetEventSlim();

            var reading = Task.Run(async () =>
            {
                start.Wait(Patience);

                try
                {
                    while (await rows.MoveNextAsync()) { }
                }
                finally
                {
                    await rows.DisposeAsync();
                }

                return true;
            });

            start.Set();
            Thread.SpinWait(Random.Shared.Next(5_000));
            await session.DisposeAsync().AsTask().WaitAsync(Patience);
            await AssertEndsAsync(reading);
        }

        await Assert.That(connection.State).IsEqualTo(System.Data.ConnectionState.Open);
        await AssertNoLockIsLeftAsync(database);
    }

    [Test]
    public async Task Rollback_and_schema_lock_have_ended_when_they_return()
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();

        var locking = session.LockSchemaAsync().AsTask();
        var rollingBack = session.RollbackAsync().AsTask();

        await Assert.That(locking.IsCompletedSuccessfully).IsTrue();
        await Assert.That(rollingBack.IsCompletedSuccessfully).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposed_session_stays_so(bool inTransaction)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        var session = await database.DataSource.OpenAsync();

        if (inTransaction)
        {
            await session.BeginAsync();
            await session.ExecuteAsync(new AdmittedStatement(Restock));
        }

        await session.DisposeAsync();
        await session.DisposeAsync();

        await Assert
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(Restock)))
            .Throws<ObjectDisposedException>();

        await Assert.That(async () => await session.BeginAsync()).Throws<ObjectDisposedException>();

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
    }

    private static Task StartAsync(IDbSession session, Waiting waiting) =>
        waiting switch
        {
            Waiting.Write => session.ExecuteAsync(new AdmittedStatement(Restock)).AsTask(),
            Waiting.WriteThatReturnsRows => ReadAsync(
                session,
                new($"{Restock.Sql} RETURNING quantity")
            ),
            _ => session.BeginAsync().AsTask(),
        };

    private static async Task ReadAsync(IDbSession session, PreparedStatement statement)
    {
        await foreach (
            var _ in session.QueryAsync(
                new AdmittedStatement(statement),
                row => row.GetValue<int>(0)
            )
        ) { }
    }

    // The driver sleeps between its attempts to take a lock, on the thread that called it. A call seen asleep several
    // times in a row is there, and not on its way to it, however loaded the machine is.
    private static async Task<Task<bool>> StartUntilItSleepsAsync(Func<Task<bool>> call)
    {
        var result = new TaskCompletionSource<Task<bool>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        var thread = new Thread(() => result.SetResult(call())) { IsBackground = true };
        thread.Start();

        using var patience = new CancellationTokenSource(Patience);

        var asleep = 0;

        while (asleep < 5)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
            asleep = thread.ThreadState.HasFlag(ThreadState.WaitSleepJoin) ? asleep + 1 : 0;
        }

        return result.Task.Unwrap();
    }

    // With the row, or with an error since the reader was closed under it: the session's ObjectDisposedException, or the
    // InvalidOperationException of the driver, which it derives from, when the close comes between the row and its value.
    private static async Task AssertEndsAsync(Task<bool> reading)
    {
        await Task.WhenAny(reading, Task.Delay(Patience));

        await Assert.That(reading.IsCompleted).IsTrue();

        await Assert
            .That(reading.Exception?.InnerException is null or InvalidOperationException)
            .IsTrue();
    }

    // Another tool, which holds its lock until disposed.
    private static async Task<SqliteConnection> HoldAsync(SqliteFileDatabase database, string begin)
    {
        var connection = new SqliteConnection(database.ConnectionString + "Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = begin;
        await command.ExecuteNonQueryAsync();

        return connection;
    }

    private static async Task AssertNoLockIsLeftAsync(SqliteFileDatabase database)
    {
        await using var next = await database.DataSource.OpenAsync();

        await next.ExecuteAsync(
            new AdmittedStatement(new("UPDATE \"catalog.widget\" SET quantity = quantity"))
        );
    }
}
