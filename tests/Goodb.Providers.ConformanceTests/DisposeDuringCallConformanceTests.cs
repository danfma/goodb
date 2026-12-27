using System.Data;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A PostgreSQL session disposed while one of its calls still waits for the server, as happens to a caller that stops
/// waiting and leaves its <c>await using</c>. The pool has one connection: the next session opens only when that one
/// came back.
/// </summary>
[Arguments(false)]
[Arguments(true)]
public sealed class DisposeDuringCallConformanceTests(bool logged)
{
    // Held by another connection, so that the second row of a query waits for it.
    private const int RowGate = 8;

    // The key of LockSchemaAsync.
    private const long SchemaGate = 444234163298;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public enum Waiting
    {
        Read,
        ReadOfALaterRow,
        Write,
        WriteThatReturnsRows,
        SchemaLock,
        Rollback,
    }

    [Test]
    [Arguments(Waiting.Read, false)]
    [Arguments(Waiting.Read, true)]
    [Arguments(Waiting.ReadOfALaterRow, false)]
    [Arguments(Waiting.ReadOfALaterRow, true)]
    [Arguments(Waiting.Write, false)]
    [Arguments(Waiting.Write, true)]
    [Arguments(Waiting.WriteThatReturnsRows, false)]
    [Arguments(Waiting.WriteThatReturnsRows, true)]
    [Arguments(Waiting.SchemaLock, true)]
    [Arguments(Waiting.Rollback, true)]
    public async Task Disposing_the_session_leaves_the_connection_to_the_running_call(
        Waiting waiting,
        bool inTransaction
    )
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();

        if (inTransaction)
        {
            await session.BeginAsync();
        }

        var running = await scene.StartAsync(session, waiting);

        // Neither throws nor waits, however often it is asked for.
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        await Assert.That(running.IsCompleted).IsFalse();

        await scene.ReleaseAsync();
        await running.WaitAsync(Patience);

        await AssertConnectionIsBackAsync(scene);
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        await AssertQuantityAsync(scene, Stored(waiting, inTransaction));
    }

    // The order of two `await using`: the transaction is disposed first, and its rollback meets the running call.
    [Test]
    [Arguments(Waiting.Read)]
    [Arguments(Waiting.ReadOfALaterRow)]
    [Arguments(Waiting.Write)]
    [Arguments(Waiting.WriteThatReturnsRows)]
    [Arguments(Waiting.SchemaLock)]
    public async Task Leaving_the_transaction_and_the_session_leaves_the_connection_to_the_running_call(
        Waiting waiting
    )
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();
        await session.BeginAsync();
        var running = await scene.StartAsync(session, waiting);

        await Assert
            .That(async () => await session.RollbackAsync().AsTask().WaitAsync(Patience))
            .Throws<NpgsqlOperationInProgressException>();

        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        await scene.ReleaseAsync();
        await running.WaitAsync(Patience);

        await AssertConnectionIsBackAsync(scene);
        await AssertQuantityAsync(scene, 1);
    }

    // The transaction that was given up does not stay for the next statement to run in.
    [Test]
    [Arguments(Waiting.Read, false)]
    [Arguments(Waiting.Write, false)]
    [Arguments(Waiting.Read, true)]
    [Arguments(Waiting.Write, true)]
    public async Task Ending_refused_while_a_call_runs_rolls_back_when_that_call_ends(
        Waiting waiting,
        bool commit
    )
    {
        await using var scene = await Scene.CreateAsync(logged);
        await using var session = await scene.DataSource.OpenAsync();
        await session.BeginAsync();
        var running = await scene.StartAsync(session, waiting);

        await Assert
            .That(async () => await EndAsync(session, commit).WaitAsync(Patience))
            .Throws<NpgsqlOperationInProgressException>();

        await scene.ReleaseAsync();
        await running.WaitAsync(Patience);
        await AssertQuantityAsync(scene, 1);
        await session.ExecuteAsync(new AdmittedStatement(SetQuantity(3)));
        await AssertQuantityAsync(scene, 3);
    }

    // What a caller does who stops waiting: the time limit throws, and the two `await using` are left.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Caller_that_stops_waiting_leaves_no_connection_behind(bool inTransaction)
    {
        await using var scene = await Scene.CreateAsync(logged);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            scene.ConnectionString,
            RecordedLog.PostgreSqlWhen(logged)
        );

        await scene.HoldTableAsync();
        var abandoned = new List<Task>();

        await Assert
            .That(async () => await GiveUpOnAQueryAsync(factory, inTransaction, abandoned))
            .Throws<TimeoutException>();

        await scene.ReleaseAsync();

        // The query gets its row, and finds the session disposed when it asks for the next one.

        await Assert
            .That(async () => await abandoned.Single().WaitAsync(Patience))
            .Throws<ObjectDisposedException>();

        await using var next = await factory.OpenSessionAsync();
        await Assert.That(await next.WidgetsByName("one").CountAsync()).IsEqualTo(1);
    }

    // The abandoned call keeps its own result, and whatever it would do next is refused.
    [Test]
    public async Task Disposed_session_takes_no_further_call_while_the_last_one_runs()
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();
        await session.BeginAsync();
        var running = await scene.StartAsync(session, Waiting.Write);

        await session.DisposeAsync().AsTask().WaitAsync(Patience);

        await AssertTakesNoCallAsync(session);

        await Assert
            .That(async () => await session.RollbackAsync())
            .Throws<ObjectDisposedException>();

        await Assert
            .That(async () => await session.CommitAsync())
            .Throws<ObjectDisposedException>();

        await scene.ReleaseAsync();
        await Assert.That(await ((Task<int>)running).WaitAsync(Patience)).IsEqualTo(1);
        await AssertTakesNoCallAsync(session);

        // The transaction was rolled back with the session: a commit says so, and a rollback has nothing left to do.

        await Assert
            .That(async () => await session.CommitAsync())
            .Throws<ObjectDisposedException>();

        await session.RollbackAsync();
        await AssertQuantityAsync(scene, 1);
    }

    // Between two rows no call runs, so the session is closed where it is disposed.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Query_of_a_session_disposed_between_two_rows_cannot_be_read_further(
        bool inTransaction
    )
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();

        if (inTransaction)
        {
            await session.BeginAsync();
        }

        var rows = session
            .QueryAsync(
                new AdmittedStatement(new("SELECT g FROM generate_series(1, 3) g")),
                row => row.GetValue<int>(0)
            )
            .GetAsyncEnumerator();

        await Assert.That(await rows.MoveNextAsync()).IsTrue();

        await session.DisposeAsync();

        await Assert.That(async () => await rows.MoveNextAsync()).Throws<ObjectDisposedException>();

        await rows.DisposeAsync();
        await AssertConnectionIsBackAsync(scene);
    }

    // No call runs, so the disposal closes: the driver reads the rest of the answer first. The caller's loop goes on
    // meanwhile, and must not touch the reader that is being closed.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Next_row_asked_while_the_session_closes_leaves_the_close_alone(
        bool inTransaction
    )
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();

        if (inTransaction)
        {
            await session.BeginAsync();
        }

        var rows = await scene.StartReadingTwoRowsAsync(session);
        var disposing = session.DisposeAsync().AsTask();
        await Assert.That(disposing.IsCompleted).IsFalse();

        await Assert
            .That(async () => await rows.MoveNextAsync().AsTask().WaitAsync(Patience))
            .Throws<ObjectDisposedException>();

        await scene.ReleaseAsync();
        await disposing.WaitAsync(Patience);
        await AssertConnectionIsBackAsync(scene);
    }

    // The order of two `await using` between two rows: the refused rollback reads the rest of the answer as it drops
    // the transaction, while the caller's loop goes on.
    [Test]
    public async Task Next_row_asked_while_a_refused_rollback_reads_the_answer_leaves_it_alone()
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();
        await session.BeginAsync();
        var rows = await scene.StartReadingTwoRowsAsync(session);
        var rollingBack = session.RollbackAsync().AsTask();
        await Assert.That(rollingBack.IsCompleted).IsFalse();

        await Assert
            .That(async () => await rows.MoveNextAsync().AsTask().WaitAsync(Patience))
            .Throws<InvalidOperationException>();

        await rows.DisposeAsync().AsTask().WaitAsync(Patience);
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        await scene.ReleaseAsync();

        await Assert
            .That(async () => await rollingBack.WaitAsync(Patience))
            .Throws<NpgsqlOperationInProgressException>();

        await AssertConnectionIsBackAsync(scene);
    }

    // BEGIN travels with the first statement, so the call has ended before anyone could dispose the session.
    [Test]
    public async Task Begin_has_ended_when_it_returns()
    {
        await using var scene = await Scene.CreateAsync(logged);
        var session = await scene.DataSource.OpenAsync();
        scene.Relay.Stall();

        var beginning = session.BeginAsync();

        await Assert.That(beginning.IsCompletedSuccessfully).IsTrue();
        scene.Relay.Resume();
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        await AssertConnectionIsBackAsync(scene);
    }

    // A handler of the driver's own event makes the close itself fail.
    [Test]
    public async Task Commit_answers_with_its_result_when_closing_the_connection_fails()
    {
        await using var scene = await Scene.CreateAsync(logged);
        await using var dataSource = NpgsqlDataSource.Create(scene.ConnectionString);
        var connection = await dataSource.OpenConnectionAsync();

        var session = new PostgreSqlSession(
            connection,
            namesTimeLimit: false,
            [],
            new PolicyCheck(allowsRoleThatBypasses: false)
        );

        await session.BeginAsync();
        await session.ExecuteAsync(new AdmittedStatement(SetQuantity(9)));
        var failed = false;

        connection.StateChange += (_, change) =>
        {
            if (change.CurrentState == ConnectionState.Closed)
            {
                failed = true;
                throw new InvalidOperationException("The close failed.");
            }
        };

        scene.Relay.Stall();
        var committing = session.CommitAsync().AsTask();
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        scene.Relay.Resume();

        await committing.WaitAsync(Patience);
        await Assert.That(failed).IsTrue();
        await AssertQuantityAsync(scene, 9);
    }

    private static async Task EndAsync(IDbSession session, bool commit)
    {
        if (commit)
        {
            await session.CommitAsync();
        }
        else
        {
            await session.RollbackAsync();
        }
    }

    private static async Task GiveUpOnAQueryAsync(
        ISessionFactory factory,
        bool inTransaction,
        List<Task> abandoned
    )
    {
        await using var session = await factory.OpenSessionAsync();

        await using var transaction = inTransaction ? await session.BeginTransactionAsync() : null;

        var counting = session.WidgetsByName("one").CountAsync().AsTask();
        abandoned.Add(counting);

        await counting.WaitAsync(TimeSpan.FromSeconds(1));
    }

    private static int Stored(Waiting waiting, bool inTransaction) =>
        waiting is Waiting.Write or Waiting.WriteThatReturnsRows && !inTransaction ? 9 : 1;

    private static PreparedStatement SetQuantity(int quantity) =>
        new($"UPDATE catalog.widget SET quantity = {quantity}");

    private static async Task AssertTakesNoCallAsync(IDbSession session)
    {
        await Assert
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(SetQuantity(2))))
            .Throws<ObjectDisposedException>();

        await Assert.That(async () => await session.BeginAsync()).Throws<ObjectDisposedException>();
    }

    private static async Task AssertConnectionIsBackAsync(Scene scene)
    {
        await using var next = await scene.DataSource.OpenAsync();
        await next.ExecuteAsync(new AdmittedStatement(new("SELECT 1")));
    }

    private static async Task AssertQuantityAsync(Scene scene, int quantity)
    {
        var rows = await scene.Harness.RowsAsync("SELECT quantity FROM catalog.widget");

        await Assert.That(rows.Single()).IsEqualTo($"{quantity}");
    }

    /// <summary>A database with one widget, a data source of one connection, and what keeps a call waiting.</summary>
    private sealed class Scene : IAsyncDisposable
    {
        private readonly NpgsqlConnection _holder;
        private Func<Task> _release = () => Task.CompletedTask;

        private Scene(
            ProviderHarness harness,
            StallingRelay relay,
            IDataSource dataSource,
            string connectionString,
            NpgsqlConnection holder
        )
        {
            Harness = harness;
            Relay = relay;
            DataSource = dataSource;
            ConnectionString = connectionString;
            _holder = holder;
        }

        public ProviderHarness Harness { get; }

        public StallingRelay Relay { get; }

        public IDataSource DataSource { get; }

        public string ConnectionString { get; }

        public static async Task<Scene> CreateAsync(bool logged)
        {
            var harness = await ProviderHarness.CreateAsync("postgres", logged);

            await harness.ExecuteAsync(
                "INSERT INTO catalog.widget (id, name, quantity) VALUES (gen_random_uuid(), 'one', 1)"
            );

            var relay = StallingRelay.To(harness.ConnectionString);

            var connectionString =
                relay.Through(harness.ConnectionString) + ";Maximum Pool Size=1;Timeout=5";

            var holder = new NpgsqlConnection(harness.ConnectionString);
            await holder.OpenAsync();

            return new Scene(
                harness,
                relay,
                GoodbPostgres.CreateDataSource(
                    connectionString,
                    RecordedLog.PostgreSqlWhen(logged)
                ),
                connectionString,
                holder
            );
        }

        /// <summary>Makes the call and returns once the server holds it.</summary>
        public async Task<Task> StartAsync(IDbSession session, Waiting waiting)
        {
            switch (waiting)
            {
                case Waiting.Read:
                    await HoldTableAsync();

                    return await BlockedAsync(
                        ReadFirstRowAsync(session, "SELECT quantity FROM catalog.widget")
                    );

                case Waiting.ReadOfALaterRow:
                    var rows = await StartReadingTwoRowsAsync(session);

                    return await BlockedAsync(ReadNextAndLeaveAsync(rows));

                case Waiting.Write:
                    await HoldRowAsync();

                    return await BlockedAsync(
                        session.ExecuteAsync(new AdmittedStatement(SetQuantity(9))).AsTask()
                    );

                case Waiting.WriteThatReturnsRows:
                    await HoldRowAsync();

                    return await BlockedAsync(
                        ReadFirstRowAsync(
                            session,
                            "UPDATE catalog.widget SET quantity = 9 RETURNING quantity"
                        )
                    );

                case Waiting.SchemaLock:
                    await HoldAsync(
                        $"SELECT pg_advisory_lock({SchemaGate})",
                        $"SELECT pg_advisory_unlock({SchemaGate})"
                    );

                    return await BlockedAsync(session.LockSchemaAsync().AsTask());

                default:
                    // No lock stalls a rollback, so its answer is held on the way back.
                    await session.ExecuteAsync(new AdmittedStatement(SetQuantity(9)));
                    Relay.Stall();

                    _release = () =>
                    {
                        Relay.Resume();

                        return Task.CompletedTask;
                    };

                    return session.RollbackAsync().AsTask();
            }
        }

        public Task HoldTableAsync() =>
            HoldAsync("BEGIN; LOCK TABLE catalog.widget IN ACCESS EXCLUSIVE MODE", "COMMIT");

        public Task ReleaseAsync() => _release();

        public async ValueTask DisposeAsync()
        {
            await _holder.DisposeAsync();
            await Relay.DisposeAsync();
            await DataSource.DisposeAsync();
            await Harness.DisposeAsync();
        }

        private static async Task<int> ReadFirstRowAsync(IDbSession session, string sql)
        {
            await foreach (
                var row in session.QueryAsync(
                    new AdmittedStatement(new(sql)),
                    fields => fields.GetValue<int>(0)
                )
            )
            {
                return row;
            }

            throw new InvalidOperationException("There is no row.");
        }

        /// <summary>A query on its first row, with a later one that waits for a lock.</summary>
        public async Task<IAsyncEnumerator<string>> StartReadingTwoRowsAsync(IDbSession session)
        {
            await HoldAsync(
                $"SELECT pg_advisory_lock({RowGate})",
                $"SELECT pg_advisory_unlock({RowGate})"
            );

            // The first row is large enough to reach the client before the second one, which waits for the lock.
            var rows = session
                .QueryAsync(
                    new AdmittedStatement(
                        new(
                            "SELECT CASE g WHEN 1 THEN 'a' WHEN 2 THEN repeat('x', 100000) "
                                + $"ELSE pg_advisory_lock({RowGate})::text END FROM generate_series(1, 3) g"
                        )
                    ),
                    fields => fields.GetValue<string>(0)
                )
                .GetAsyncEnumerator();

            await Assert.That(await rows.MoveNextAsync()).IsTrue();

            return rows;
        }

        private static async Task ReadNextAndLeaveAsync(IAsyncEnumerator<string> rows)
        {
            await using var reading = rows;
            await Assert.That(await reading.MoveNextAsync()).IsTrue();
        }

        private Task HoldRowAsync() =>
            HoldAsync("BEGIN; SELECT * FROM catalog.widget FOR UPDATE", "COMMIT");

        private async Task HoldAsync(string hold, string release)
        {
            await RunAsync(hold);
            _release = () => RunAsync(release);
        }

        private async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, _holder);
            await command.ExecuteNonQueryAsync();
        }

        private async Task<Task> BlockedAsync(Task call)
        {
            using var patience = new CancellationTokenSource(Patience);

            while (
                (
                    await Harness.RowsAsync(
                        "SELECT count(*) FROM pg_stat_activity "
                            + "WHERE datname = current_database() AND wait_event_type = 'Lock'"
                    )
                ).Single() == "0"
            )
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
            }

            return call;
        }
    }
}
