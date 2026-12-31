using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Writes against a SQLite file that another session holds a lock on.</summary>
public sealed class SqliteLockTests
{
    private const int Busy = 5;

    private static readonly TimeSpan Held = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CancelledAfter = TimeSpan.FromMilliseconds(500);

    // Less than the second that one blocked attempt of the driver would add to a wait.
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(900);

    public enum Write
    {
        UpdateCounted,
        UpdateReturning,
        Insert,
    }

    private static PreparedStatement RestockAll =>
        new("UPDATE \"catalog.widget\" SET quantity = 7 RETURNING quantity");

    [Test]
    [Arguments(Write.UpdateCounted)]
    [Arguments(Write.UpdateReturning)]
    [Arguments(Write.Insert)]
    public async Task Write_waits_for_a_session_that_is_reading(Write write)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id, Guid.NewGuid());
        var reading = await database.HoldReadLockAsync();
        await using var writer = await database.Factory.OpenSessionAsync();

        var started = Stopwatch.StartNew();
        var writing = Task.Run(() => RunAsync(writer, write, id));
        await Task.Delay(Held);
        await reading.DisposeAsync();
        await writing;

        await Assert.That(started.Elapsed).IsGreaterThanOrEqualTo(Held);
    }

    [Test]
    [Arguments(Write.UpdateCounted)]
    [Arguments(Write.UpdateReturning)]
    [Arguments(Write.Insert)]
    public async Task Eight_sessions_write_one_row_two_hundred_times_each(Write write)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id);

        var writers = Enumerable
            .Range(0, 8)
            .Select(_ => Task.Run(() => WriteRepeatedlyAsync(database, write, id, times: 200)));

        await Task.WhenAll(writers);
    }

    // Judged by the turns that others take while one waits, and not by a time: a busy machine makes a turn long, and
    // never makes it another's. So no wait has a limit of its own, and the five minutes are for a turn that nobody gets.
    [Test]
    [Timeout(300_000)]
    [Arguments(Write.UpdateCounted)]
    [Arguments(Write.UpdateReturning)]
    [Arguments(Write.Insert)]
    public async Task Waiting_writer_is_not_starved_by_sessions_writing_continuously(
        Write write,
        CancellationToken cancellationToken
    )
    {
        const int continuousSessions = 4;

        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=0");
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Ahead of a session that asks there is at most one turn of each of the others.
        var turns = new WriteTurns(mostAhead: continuousSessions);
        using var allStarted = new CountdownEvent(continuousSessions);

        var continuousWriters = Enumerable
            .Range(0, continuousSessions)
            .Select(_ =>
                Task.Run(() =>
                    WriteContinuouslyAsync(database, write, id, turns, allStarted, stop.Token)
                )
            )
            .ToArray();

        try
        {
            await using var waiting = await database.DataSource.OpenAsync(cancellationToken);

            while (!allStarted.IsSet && !continuousWriters.Any(writer => writer.IsCompleted))
            {
                await Task.Delay(5, cancellationToken);
            }

            var turnsBefore = turns.Taken;

            for (var round = 0; round < 10; round++)
            {
                await WriteInTurnAsync(waiting, write, turns, cancellationToken);
            }

            await Assert.That(turns.MostPassedOver).IsLessThanOrEqualTo(continuousSessions);
            await Assert.That(turns.Taken - turnsBefore).IsGreaterThan(10);
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(continuousWriters);
        }
    }

    [Test]
    public async Task Another_session_can_write_after_SQLite_rolls_back_a_transaction()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=2");
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var first = await database.DataSource.OpenAsync();
        await first.BeginAsync();

        var duplicate = new PreparedStatement(
            "INSERT OR ROLLBACK INTO \"catalog.widget\" SELECT * FROM \"catalog.widget\""
        );

        await Assert
            .That(async () => await first.ExecuteAsync(new AdmittedStatement(duplicate)))
            .Throws<SqliteException>();

        // Without disposing the first session, its write turn is already free because SQLite ended the transaction.
        await using var second = await database.Factory.OpenSessionAsync();
        var writing = second.CreateWidget(Guid.NewGuid(), "after-auto-rollback", 1).AsTask();

        // A write that has to wait for nothing ends before its call returns.
        await Assert.That(writing.IsCompleted).IsTrue();
        await writing;
        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
    }

    [Test]
    [NotInParallel]
    public async Task Waiting_writers_acquire_the_lock_in_arrival_order()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=5");
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var holder = await database.Factory.OpenSessionAsync();
        await using var holding = await holder.BeginTransactionAsync();

        var sessions = new ISession[4];

        try
        {
            for (var i = 0; i < sessions.Length; i++)
            {
                sessions[i] = await database.Factory.OpenSessionAsync();
            }

            var acquiredOrder = new List<int>();
            var orderLock = new Lock();
            var waiting = new List<Task>();

            for (var index = 0; index < sessions.Length; index++)
            {
                waiting.Add(AcquireAndWriteAsync(sessions[index], index + 1));
            }

            await holding.CommitAsync();
            await Task.WhenAll(waiting);

            await Assert.That(string.Join(",", acquiredOrder)).IsEqualTo("1,2,3,4");

            async Task AcquireAndWriteAsync(ISession session, int writerNumber)
            {
                await using var transaction = await session.BeginTransactionAsync();

                lock (orderLock)
                {
                    acquiredOrder.Add(writerNumber);
                }

                await session.SetWidgetQuantity(id, writerNumber);
                await transaction.CommitAsync();
            }
        }
        finally
        {
            foreach (var session in sessions)
            {
                if (session is not null)
                {
                    await session.DisposeAsync();
                }
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposing_a_session_waiting_for_another_writer_ends_its_wait_at_once(
        bool inTransaction
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=0");
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var holder = await database.Factory.OpenSessionAsync();
        await using var holding = await holder.BeginTransactionAsync();

        var waiter = await database.Factory.OpenSessionAsync();

        // Each is in the queue when its call returns.
        var waiting = inTransaction
            ? (Task)waiter.BeginTransactionAsync().AsTask()
            : waiter.CreateWidget(Guid.NewGuid(), "abandoned", 1).AsTask();

        await Assert.That(waiting.IsCompleted).IsFalse();
        await waiter.DisposeAsync();

        // The other writer still has the turn and the wait has no limit, so only the dispose can end it. The minute is
        // for a wait that nothing ends.
        await Assert
            .That(async () => await waiting.WaitAsync(TimeSpan.FromMinutes(1)))
            .Throws<ObjectDisposedException>();

        await holding.CommitAsync();
        await using var after = await database.Factory.OpenSessionAsync();
        await after.SetWidgetQuantity(id, 9);
        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(9);
    }

    [Test]
    [NotInParallel]
    public async Task Shared_in_memory_URI_and_connection_string_share_a_write_queue()
    {
        var name = $"goodb_lock_{Guid.NewGuid():N}";

        await using var uriDataSource = GoodbSqlite.CreateDataSource(
            $"Data Source=file:{name}?mode=memory&cache=shared;Default Timeout=5"
        );

        await using var namedDataSource = GoodbSqlite.CreateDataSource(
            $"Data Source={name};Mode=Memory;Cache=Shared;Default Timeout=5"
        );

        await GoodbSqlite.EnsureCreatedAsync(uriDataSource);
        await using var holder = await namedDataSource.OpenAsync();
        await holder.BeginAsync();

        var sessions = new IDbSession[4];

        try
        {
            sessions[0] = await uriDataSource.OpenAsync();
            sessions[1] = await namedDataSource.OpenAsync();
            sessions[2] = await uriDataSource.OpenAsync();
            sessions[3] = await namedDataSource.OpenAsync();

            var acquiredOrder = new List<int>();
            var orderLock = new Lock();
            var waiting = new List<Task>();

            for (var index = 0; index < sessions.Length; index++)
            {
                waiting.Add(AcquireAndCommitAsync(sessions[index], index + 1));
            }

            await holder.CommitAsync();
            await Task.WhenAll(waiting);

            await Assert.That(string.Join(",", acquiredOrder)).IsEqualTo("1,2,3,4");

            async Task AcquireAndCommitAsync(IDbSession session, int writerNumber)
            {
                await session.BeginAsync();

                lock (orderLock)
                {
                    acquiredOrder.Add(writerNumber);
                }

                await Task.Delay(25);
                await session.CommitAsync();
            }
        }
        finally
        {
            foreach (var session in sessions)
            {
                if (session is not null)
                {
                    await session.DisposeAsync();
                }
            }
        }
    }

    [Test]
    public async Task Large_default_timeout_does_not_fail_or_deadlock_waiting_writers()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=10000000");

        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();

        await using var holding = await first.BeginTransactionAsync();
        var waiting = Task.Run(() => second.SetWidgetQuantity(id, 7).AsTask());
        await Task.Delay(100);
        await holding.CommitAsync();
        await waiting;

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

    [Test]
    [NotInParallel]
    [Arguments(Write.UpdateCounted)]
    [Arguments(Write.UpdateReturning)]
    [Arguments(Write.Insert)]
    public async Task Wait_ends_at_the_default_timeout_and_nothing_is_written(Write write)
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=2");
        var id = Guid.NewGuid();
        await database.SeedAsync(id, Guid.NewGuid());
        await using var writer = await database.Factory.OpenSessionAsync();

        await using (await database.HoldReadLockAsync())
        {
            var started = Stopwatch.StartNew();

            await Assert.That(await BusyCodeOf(() => RunAsync(writer, write, id))).IsEqualTo(Busy);

            await Assert
                .That(started.Elapsed)
                .IsBetween(TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(2) + Slack);
        }

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
        await AssertNoLockIsLeftAsync(database, writer);
    }

    [Test]
    [NotInParallel]
    [Arguments(Write.UpdateCounted)]
    [Arguments(Write.UpdateReturning)]
    [Arguments(Write.Insert)]
    public async Task Cancelled_token_ends_the_wait_and_nothing_is_written(Write write)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id, Guid.NewGuid());
        await using var writer = await database.Factory.OpenSessionAsync();

        await using (await database.HoldReadLockAsync())
        {
            using var cancellation = new CancellationTokenSource(CancelledAfter);
            var started = Stopwatch.StartNew();

            await Assert
                .That(async () =>
                    await Task.Run(() => RunAsync(writer, write, id, cancellation.Token))
                )
                .Throws<OperationCanceledException>();

            await Assert.That(started.Elapsed).IsLessThan(CancelledAfter + Slack);
        }

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
        await AssertNoLockIsLeftAsync(database, writer);
    }

    [Test]
    public async Task Enumeration_of_a_write_that_cannot_commit_gives_no_row()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=1");
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        await using var session = await database.DataSource.OpenAsync();
        var given = new List<int>();

        await using (await database.HoldReadLockAsync())
        {
            var enumeration = async () =>
            {
                await foreach (
                    var quantity in session.QueryAsync(
                        new AdmittedStatement(RestockAll),
                        static row => row.GetValue<int>(0)
                    )
                )
                {
                    given.Add(quantity);
                    break;
                }

                return given.Count;
            };

            await Assert.That(await BusyCodeOf(enumeration)).IsEqualTo(Busy);
        }

        await Assert.That(given).IsEmpty();
        await Assert.That(await database.QuantityOfAsync(first)).IsEqualTo(1);
    }

    [Test]
    public async Task Leaving_the_enumeration_of_a_write_early_keeps_the_whole_write()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        await using var session = await database.DataSource.OpenAsync();

        await foreach (
            var _ in session.QueryAsync(
                new AdmittedStatement(RestockAll),
                static row => row.GetValue<int>(0)
            )
        )
        {
            // Committed by the time the first row is given.
            await Assert.That(await database.QuantityOfAsync(second)).IsEqualTo(7);
            break;
        }

        await Assert.That(await database.QuantityOfAsync(first)).IsEqualTo(7);
    }

    [Test]
    [Arguments(Write.UpdateCounted)]
    [Arguments(Write.UpdateReturning)]
    public async Task Session_writes_while_it_enumerates_its_own_query(Write write)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        await using var session = await database.Factory.OpenSessionAsync();
        var read = 0;

        await foreach (var widget in session.WidgetsByName("seeded"))
        {
            await RunAsync(session, write, widget.Id);
            read++;
        }

        await Assert.That(read).IsEqualTo(2);
        await Assert.That(await database.QuantityOfAsync(second)).IsEqualTo(7);
    }

    [Test]
    public async Task Failed_write_leaves_no_lock_and_the_session_usable()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=2");
        var id = Guid.NewGuid();
        await database.SeedAsync(id, Guid.NewGuid());
        await using var session = await database.Factory.OpenSessionAsync();

        await foreach (var _ in session.WidgetsByName("seeded"))
        {
            await Assert
                .That(async () => await session.CreateWidget(id, "duplicate", 1))
                .Throws<SqliteException>();
        }

        await AssertNoLockIsLeftAsync(database, session);
    }

    [Test]
    public async Task Second_transaction_waits_for_the_first_and_reads_what_it_wrote()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();

        await using var holding = await first.BeginTransactionAsync();
        var waiting = Task.Run(() => IncrementAsync(second, id));
        await Task.Delay(Held);

        // BEGIN is immediate: the second transaction has not begun, so it has read nothing that could go stale.
        await Assert.That(waiting.IsCompleted).IsFalse();

        await IncrementWithinAsync(first, id);
        await holding.CommitAsync();
        await waiting;

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(3);
    }

    [Test]
    [NotInParallel]
    public async Task Begin_ends_at_the_default_timeout()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=2");
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();

        await using (await first.BeginTransactionAsync())
        {
            var started = Stopwatch.StartNew();
            var begin = async () => await second.BeginTransactionAsync();

            await Assert.That(await BusyCodeOf(begin)).IsEqualTo(Busy);

            await Assert
                .That(started.Elapsed)
                .IsBetween(TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(2) + Slack);
        }

        await AssertNoLockIsLeftAsync(database, second);
    }

    [Test]
    [NotInParallel]
    public async Task Cancelled_token_ends_the_wait_to_begin()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();

        await using (await first.BeginTransactionAsync())
        {
            using var cancellation = new CancellationTokenSource(CancelledAfter);
            var started = Stopwatch.StartNew();

            await Assert
                .That(async () =>
                    await Task.Run(async () =>
                        await second.BeginTransactionAsync(cancellation.Token)
                    )
                )
                .Throws<OperationCanceledException>();

            await Assert.That(started.Elapsed).IsLessThan(CancelledAfter + Slack);
        }

        await AssertNoLockIsLeftAsync(database, second);
    }

    // With a busy timeout of SQLite itself, an attempt would block its thread and not see the token.
    [Test]
    public async Task Connection_of_a_session_has_no_busy_timeout_of_SQLite()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        var timeouts = new List<int>();

        await foreach (
            var timeout in session.QueryAsync(
                new AdmittedStatement(new("PRAGMA busy_timeout")),
                static row => row.GetValue<int>(0)
            )
        )
        {
            timeouts.Add(timeout);
        }

        await Assert.That(timeouts).IsEquivalentTo([0]);
    }

    [Test]
    public async Task Commit_waits_for_a_session_that_is_reading()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id, Guid.NewGuid());
        var reading = await database.HoldReadLockAsync();
        await using var session = await database.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        await session.RestockWidget(id, 7);

        var committing = Task.Run(async () => await transaction.CommitAsync());
        await Task.Delay(Held);
        await reading.DisposeAsync();
        await committing;

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Commit_that_gives_up_is_an_error_and_keeps_nothing(bool cancelled)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(
            cancelled ? "" : "Default Timeout=2"
        );

        var id = Guid.NewGuid();
        await database.SeedAsync(id, Guid.NewGuid());
        await using var session = await database.Factory.OpenSessionAsync();
        using var cancellation = new CancellationTokenSource();

        await using (await database.HoldReadLockAsync())
        {
            await using var transaction = await session.BeginTransactionAsync();
            await session.RestockWidget(id, 7);

            if (cancelled)
            {
                cancellation.CancelAfter(CancelledAfter);
            }

            var started = Stopwatch.StartNew();

            var commit = async () =>
                await Task.Run(async () => await transaction.CommitAsync(cancellation.Token));

            if (cancelled)
            {
                await Assert.That(commit).Throws<OperationCanceledException>();
            }
            else
            {
                await Assert.That(commit).Throws<SqliteException>();
            }

            await Assert
                .That(started.Elapsed)
                .IsLessThan((cancelled ? CancelledAfter : TimeSpan.FromSeconds(2)) + Slack);
        }

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
        await AssertNoLockIsLeftAsync(database, session);
    }

    // Run inside the waiting transaction, the second call would report a success that a commit giving up takes back.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Session_that_is_waiting_to_commit_refuses_another_call(bool inTransaction)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        var reading = await database.HoldReadLockAsync();
        await using var session = await database.Factory.OpenSessionAsync();
        await using var transaction = inTransaction ? await session.BeginTransactionAsync() : null;
        var waiting = await StartWaitingToCommitAsync(session, transaction, first);

        await Assert
            .That(async () => await session.SetWidgetQuantity(second, 9))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.GetAsync(new WidgetKey(first)))
            .Throws<InvalidOperationException>();

        await reading.DisposeAsync();
        await waiting;
        await Assert.That(await database.QuantityOfAsync(first)).IsEqualTo(7);
        await Assert.That(await database.QuantityOfAsync(second)).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposing_a_session_that_is_waiting_to_commit_leaves_no_lock(
        bool inTransaction
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        var reading = await database.HoldReadLockAsync();
        var session = await database.Factory.OpenSessionAsync();
        var transaction = inTransaction ? await session.BeginTransactionAsync() : null;
        var waiting = await StartWaitingToCommitAsync(session, transaction, first);

        await session.DisposeAsync();
        await reading.DisposeAsync();

        await Assert.That(async () => await waiting).Throws<ObjectDisposedException>();
        await Assert.That(await database.QuantityOfAsync(first)).IsEqualTo(1);
        await using var other = await database.Factory.OpenSessionAsync();
        await other.SetWidgetQuantity(second, 9);
    }

    [Test]
    public async Task Rollback_gives_up_a_commit_that_is_waiting()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        var reading = await database.HoldReadLockAsync();
        await using var session = await database.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var committing = await StartWaitingToCommitAsync(session, transaction, first);

        await transaction.RollbackAsync();

        await Assert.That(async () => await committing).Throws<InvalidOperationException>();
        await reading.DisposeAsync();
        await Assert.That(await database.QuantityOfAsync(first)).IsEqualTo(1);
        await AssertNoLockIsLeftAsync(database, session);
    }

    // The second commit is refused, and the transaction is still the one that waits: it can be given up.
    [Test]
    public async Task Second_commit_leaves_the_waiting_one_its_transaction()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await database.SeedAsync(first, second);
        var reading = await database.HoldReadLockAsync();
        await using var session = await database.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var committing = await StartWaitingToCommitAsync(session, transaction, first);

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();

        await transaction.RollbackAsync();

        await Assert.That(async () => await committing).Throws<InvalidOperationException>();
        await reading.DisposeAsync();
        await Assert.That(await database.QuantityOfAsync(first)).IsEqualTo(1);
        await AssertNoLockIsLeftAsync(database, session);
    }

    // Going on would commit each statement on its own, outside the transaction the caller believes to be in.
    [Test]
    public async Task Transaction_that_SQLite_rolled_back_by_itself_takes_no_more_statements()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();

        var duplicate = new PreparedStatement(
            "INSERT OR ROLLBACK INTO \"catalog.widget\" SELECT * FROM \"catalog.widget\""
        );

        await Assert
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(duplicate)))
            .Throws<SqliteException>();

        await Assert
            .That(async () =>
                await session.ExecuteAsync(
                    new AdmittedStatement(new("UPDATE \"catalog.widget\" SET quantity = 7"))
                )
            )
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.CommitAsync())
            .Throws<InvalidOperationException>();

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
    }

    // What the guide warns of: a transaction begun by another tool is deferred unless it says otherwise.
    [Test]
    public async Task Two_deferred_transactions_that_read_and_then_write_cannot_both_go_on()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=1");
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var first = new SqliteConnection(database.ConnectionString);
        await using var second = new SqliteConnection(database.ConnectionString);
        await first.OpenAsync();
        await second.OpenAsync();
        await using var firstTransaction = first.BeginTransaction(deferred: true);
        await using var secondTransaction = second.BeginTransaction(deferred: true);
        const string read = "SELECT quantity FROM \"catalog.widget\"";
        const string write = "UPDATE \"catalog.widget\" SET quantity = 2";
        await ExecuteAsync(first, firstTransaction, read);
        await ExecuteAsync(second, secondTransaction, read);
        await ExecuteAsync(first, firstTransaction, write);

        await Assert
            .That(await BusyCodeOf(() => ExecuteAsync(second, secondTransaction, write)))
            .IsEqualTo(Busy);
    }

    private static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql
    )
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        return await command.ExecuteNonQueryAsync();
    }

    // A write on the session, or the commit of its transaction, held back by the reader.
    private static async Task<Task> StartWaitingToCommitAsync(
        ISession session,
        ISessionTransaction? transaction,
        Guid id
    )
    {
        if (transaction is null)
        {
            var writing = session.RestockWidget(id, 7).AsTask();
            await Task.Delay(Held);

            return writing;
        }

        await session.RestockWidget(id, 7);
        var committing = transaction.CommitAsync().AsTask();
        await Task.Delay(Held);

        return committing;
    }

    private static async Task IncrementAsync(ISession session, Guid id)
    {
        await using var transaction = await session.BeginTransactionAsync();
        await IncrementWithinAsync(session, id);
        await transaction.CommitAsync();
    }

    private static async Task IncrementWithinAsync(ISession session, Guid id)
    {
        var widget = await session.GetAsync(new WidgetKey(id));
        await session.SetWidgetQuantity(id, widget!.Quantity + 1);
    }

    private static async Task<int> RunAsync(
        ISession session,
        Write write,
        Guid id,
        CancellationToken cancellationToken = default
    )
    {
        switch (write)
        {
            case Write.UpdateCounted:
                return await session.SetWidgetQuantity(id, 7, cancellationToken);
            case Write.UpdateReturning:
                return await session.RestockWidget(id, 7, cancellationToken) ?? 0;
            default:
                await session.CreateWidget(Guid.NewGuid(), "new", 1, cancellationToken);
                return 1;
        }
    }

    // Ends by itself once a session was passed over, so that the one that waits comes to its turn and the test fails.
    private static async Task WriteContinuouslyAsync(
        SqliteFileDatabase database,
        Write write,
        Guid id,
        WriteTurns turns,
        CountdownEvent allStarted,
        CancellationToken stop
    )
    {
        await using var session = await database.Factory.OpenSessionAsync(CancellationToken.None);
        var announced = false;

        while (!stop.IsCancellationRequested && turns.InOrder)
        {
            try
            {
                // What the call does before it first waits is to join the queue.
                var place = new WriteTurns.Place();
                var beginning = session.BeginTransactionAsync(stop);
                turns.Join(place);
                await using var transaction = await beginning;
                turns.Take(place);

                await RunAsync(session, write, id, stop);
                await Task.Delay(5, stop);
                await transaction.CommitAsync(stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!announced)
            {
                announced = true;
                allStarted.Signal();
            }
        }
    }

    // A write in a transaction of its own. Its parameters are bound after it began, which is when it has its turn: that is
    // why the SQL is written here, and a generated unit, which binds its own, is not called.
    private static async Task WriteInTurnAsync(
        IDbSession session,
        Write write,
        WriteTurns turns,
        CancellationToken cancellationToken
    )
    {
        var place = new WriteTurns.Place();

        var statement = new AdmittedStatement(
            new PreparedStatement(SqlOf(write), _ => turns.Take(place))
        );

        var writing =
            write == Write.UpdateReturning
                ? ReadToTheEndAsync(session, statement, cancellationToken)
                : session.ExecuteAsync(statement, cancellationToken).AsTask();

        turns.Join(place);
        await writing;
    }

    private static async Task ReadToTheEndAsync(
        IDbSession session,
        AdmittedStatement statement,
        CancellationToken cancellationToken
    )
    {
        await foreach (
            var _ in session.QueryAsync(
                statement,
                static row => row.GetValue<int>(0),
                cancellationToken
            )
        ) { }
    }

    private static string SqlOf(Write write) =>
        write switch
        {
            Write.UpdateCounted => "UPDATE \"catalog.widget\" SET quantity = 7",
            Write.UpdateReturning => RestockAll.Sql,
            _ => "INSERT INTO \"catalog.widget\" (id, name, quantity) "
                + "VALUES (lower(hex(randomblob(16))), 'new', 1)",
        };

    private static async Task WriteRepeatedlyAsync(
        SqliteFileDatabase database,
        Write write,
        Guid id,
        int times
    )
    {
        await using var session = await database.Factory.OpenSessionAsync();

        for (var time = 0; time < times; time++)
        {
            await RunAsync(session, write, id);
        }
    }

    // Both the session that failed and another one can write at once.
    private static async Task AssertNoLockIsLeftAsync(SqliteFileDatabase database, ISession failed)
    {
        await using var other = await database.Factory.OpenSessionAsync();

        await other.CreateWidget(Guid.NewGuid(), "after", 1);
        await failed.CreateWidget(Guid.NewGuid(), "after", 1);
    }

    private static async Task<int> BusyCodeOf<TResult>(Func<Task<TResult>> call)
    {
        try
        {
            await call();
            return 0;
        }
        catch (SqliteException exception)
        {
            return exception.SqliteErrorCode;
        }
    }

    /// <summary>
    /// Counts the turns to write as they are taken, and keeps how often a session that waited was passed over. One that
    /// still waits counts too, or a session that never comes to its turn would not be seen.
    /// </summary>
    /// <param name="mostAhead">The turns that may come before that of a session that asks.</param>
    private sealed class WriteTurns(int mostAhead)
    {
        private readonly Lock _gate = new();
        private readonly HashSet<Place> _waiting = [];

        private int _taken;
        private int _mostPassedOver;

        public int Taken => Volatile.Read(ref _taken);

        public int MostPassedOver => Volatile.Read(ref _mostPassedOver);

        public bool InOrder => MostPassedOver <= mostAhead;

        /// <summary>Called once the session is in the queue. It may have had its turn already.</summary>
        public void Join(Place place)
        {
            lock (_gate)
            {
                if (!place.HadItsTurn)
                {
                    _waiting.Add(place);
                }
            }
        }

        /// <summary>Called by the session that has the turn, so no other takes one meanwhile.</summary>
        public void Take(Place place)
        {
            lock (_gate)
            {
                place.HadItsTurn = true;
                _waiting.Remove(place);
                _taken++;

                foreach (var waiting in _waiting)
                {
                    _mostPassedOver = Math.Max(_mostPassedOver, ++waiting.PassedOver);
                }
            }
        }

        public sealed class Place
        {
            public bool HadItsTurn { get; set; }

            public int PassedOver { get; set; }
        }
    }
}
