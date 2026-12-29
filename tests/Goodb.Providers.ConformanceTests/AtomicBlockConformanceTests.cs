using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Atomics;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The block <c>atomic</c> (070): each mode, without a transaction, in one of the session and in one of the application.
/// </summary>
public sealed class AtomicBlockConformanceTests
{
    private const string Transaction = "transaction";
    private const string Checkpoint = "checkpoint";

    private static readonly string[] Positions = ["before", "first", "middle", "last", "after"];

    private static readonly string[] InBlock = ["first", "middle", "last"];

    private static readonly string[] Providers = ["postgres", "sqlite"];
    private static readonly bool[] Logging = [false, true];
    private static readonly string[] Modes = [Transaction, Checkpoint];
    private static readonly string[] Kinds = ["duplicate", "suppressed", "unreadable"];

    public enum Caller
    {
        None,
        Session,
        Application,
    }

    public static IEnumerable<(string, string, Caller)> Cells() =>
        from provider in Providers
        from mode in Modes
        from caller in Enum.GetValues<Caller>()
        select (provider, mode, caller);

    // A command that nothing reads back gives the converter nothing to fail at.
    public static IEnumerable<(string, string, Caller, string, string)> Failures() =>
        from cell in Cells()
        where !IsRefused(cell.Item2, cell.Item3)
        from kind in Kinds
        from position in Positions
        where kind != "unreadable" || position is not ("before" or "after")
        select (cell.Item1, cell.Item2, cell.Item3, kind, position);

    [Test]
    [MethodDataSource(nameof(Cells))]
    public async Task A_mutation_that_succeeds_keeps_all_that_it_wrote(
        string provider,
        string mode,
        Caller caller
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var work = await Work.StartAsync(harness, caller);

        if (IsRefused(mode, caller))
        {
            await Assert
                .That(async () => await PlaceAsync(work.Session, mode, Positions))
                .Throws<InvalidOperationException>()
                .WithMessageMatching("*atomic(mode: \"checkpoint\")*");

            await Assert.That(await KeptAsync(harness)).IsEqualTo("");

            return;
        }

        await PlaceAsync(work.Session, mode, Positions);
        await work.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,before,first,last,middle");
    }

    [Test]
    [MethodDataSource(nameof(Failures))]
    public async Task A_failure_undoes_what_the_cell_says(
        string provider,
        string mode,
        Caller caller,
        string kind,
        string position
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await SuppressAsync(harness, provider);
        var failing = kind + "-" + position;
        var labels = Positions.Select(x => x == position ? failing : x).ToArray();

        if (kind == "duplicate")
        {
            await using var other = await harness.Factory.OpenSessionAsync();
            await other.AddEntry(new Label(failing));
        }

        await using var work = await Work.StartAsync(harness, caller);

        await Assert
            .That(async () => await PlaceAsync(work.Session, mode, labels))
            .Throws<Exception>();

        var outcome = await work.FinishAsync();

        var kept = await KeptAsync(harness);
        var seeded = kind == "duplicate" ? failing : null;
        var expected = Expected(provider, mode, caller, kind, position, seeded);

        await Assert.That((outcome, kept)).IsEqualTo(expected);
    }

    [Test]
    [MethodDataSource(nameof(Cells))]
    public async Task A_cancellation_in_a_block_undoes_it(
        string provider,
        string mode,
        Caller caller
    )
    {
        if (IsRefused(mode, caller))
        {
            return;
        }

        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var work = await Work.StartAsync(harness, caller);
        using var cancellation = new CancellationTokenSource();
        await using var blocker = await BlockerAsync(harness, provider, "middle", cancellation);
        var first = blocker is null ? "cancel-" + Guid.NewGuid() : "first";

        if (blocker is null)
        {
            LabelConverter.OnRead[first] = cancellation.Cancel;
        }

        await Assert
            .That(async () =>
                await PlaceAsync(
                    work.Session,
                    mode,
                    ["before", first, "middle", "last", "after"],
                    cancellation.Token
                )
            )
            .Throws<OperationCanceledException>();

        if (blocker is not null)
        {
            await blocker.RollbackAsync();
        }

        var outcome = await work.FinishAsync();
        var kept = await KeptAsync(harness);

        // As a failure of a statement of the block, save that PostgreSQL has rolled nothing else back.
        var expected = (mode, caller) switch
        {
            (Transaction, Caller.None) => ("done", "before"),
            (Transaction, Caller.Session) => ("refused", ""),
            _ => ("done", "before,more"),
        };

        await Assert.That((outcome, kept)).IsEqualTo(expected);
    }

    // Cancelled when the last answer of the block is read, so that what ends the block is what finds the token.
    [Test]
    [MethodDataSource(nameof(CheckpointEnds))]
    public async Task A_checkpoint_that_is_cancelled_as_it_ends_is_undone(
        string provider,
        bool logged,
        Caller caller
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        await using var work = await Work.StartAsync(harness, caller);
        using var cancellation = new CancellationTokenSource();
        var last = "cancel-" + Guid.NewGuid();
        LabelConverter.OnRead[last] = cancellation.Cancel;

        await Assert
            .That(async () =>
                await PlaceAsync(
                    work.Session,
                    Checkpoint,
                    ["before", "first", "middle", last, "after"],
                    cancellation.Token
                )
            )
            .Throws<OperationCanceledException>();

        var outcome = await work.FinishAsync();
        var kept = await KeptAsync(harness);

        await Assert.That((outcome, kept)).IsEqualTo(("done", "before,more"));
    }

    // Nothing of the block has run, so the transaction of the caller stays as it was.
    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_checkpoint_that_is_cancelled_before_it_is_set_forbids_nothing(
        string provider,
        bool logged
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        await session.AddEntry(new Label("before"));

        await Assert
            .That(async () => await session.BeginCheckpointAsync(new CancellationToken(true)))
            .Throws<OperationCanceledException>();

        await transaction.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("before");
    }

    public static IEnumerable<(string, bool, Caller)> CheckpointEnds() =>
        from provider in Providers
        from logged in Logging
        from caller in new[] { Caller.Session, Caller.Application }
        // A session over a connection of the application is made without the log.
        where !logged || caller == Caller.Session
        select (provider, logged, caller);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_a_block_what_was_written_before_a_failure_stays(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddEntry(new Label("taken"));

        await Assert
            .That(async () =>
                await session.PlaceWithoutABlock(new Label("first"), new Label("taken"))
            )
            .Throws<DbException>();

        // PostgreSQL undoes a batch of one round trip by itself, which nothing promises.
        var expected = provider == "postgres" ? "taken" : "first,taken";
        await Assert.That(await KeptAsync(harness)).IsEqualTo(expected);
    }

    // The converter is asked for the first time by the comparison, once the shelf is written.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_converter_that_fails_between_two_commands_forbids_the_commit(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () =>
                    await session.Shelve(1, new Label("ada"), 1, new Label("unwritable"))
                )
                .Throws<FormatException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await session.Shelves().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_block_that_failed_leaves_the_one_before_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddEntry(new Label("taken"));

        await Assert
            .That(async () =>
                await session.TwoBlocks(new Label("first"), new Label("second"), new Label("taken"))
            )
            .Throws<DbException>();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("first,taken");
    }

    // Its count is dropped, so nobody would see that the row is not there (081).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_without_a_name_that_writes_no_row_undoes_its_block(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await SuppressAsync(harness, provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.TwoBlocks(
                    new Label("first"),
                    new Label("suppressed-second"),
                    new Label("third")
                )
            )
            .Throws<InvalidOperationException>()
            .WithMessageContaining("wrote no row");

        await Assert.That(await KeptAsync(harness)).IsEqualTo("first");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_block_gives_what_its_last_command_gives(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddEntry(new Label("one"));
        await session.AddEntry(new Label("other"));

        await session.TallyRemoved(Guid.NewGuid(), new Label("one"), new Label("other"));
        await session.AddEntry(new Label("old"));
        var renamed = await session.Rename(new Label("old"), new Label("new"));
        var missing = await session.Rename(new Label("old"), new Label("newer"));
        var totals = await session.Tallies().ToListAsync();

        await Assert.That(totals.Single().Total).IsEqualTo(1);
        await Assert.That(renamed?.Text).IsEqualTo("new");
        await Assert.That(missing is null).IsTrue();
    }

    // A statement, and a savepoint inside what the session began, is still there for the caller to commit around.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_checkpoint_inside_a_savepoint_of_the_application_undoes_itself_alone(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var work = await Work.StartAsync(harness, Caller.Application);
        await using var unit = await work.Session.JoinOrBeginTransactionAsync();
        await work.Session.AddEntry(new Label("unit"));

        await Assert
            .That(async () =>
                await work.Session.CheckpointAlone(new Label("first"), new Label("unit"))
            )
            .Throws<DbException>();

        await work.Session.AddEntry(new Label("more"));
        await unit.CommitAsync();
        await work.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("more,unit");
    }

    // The checkpoint finds the token as it ends, inside of what JoinOrBeginTransactionAsync began in a transaction of the
    // application: a savepoint inside a savepoint.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_cancelled_checkpoint_inside_a_savepoint_of_the_application_undoes_itself_alone(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var work = await Work.StartAsync(harness, Caller.Application);
        await using var unit = await work.Session.JoinOrBeginTransactionAsync();
        await work.Session.AddEntry(new Label("unit"));
        using var cancellation = new CancellationTokenSource();
        var last = "cancel-" + Guid.NewGuid();
        LabelConverter.OnRead[last] = cancellation.Cancel;

        await Assert
            .That(async () =>
                await PlaceAsync(
                    work.Session,
                    Checkpoint,
                    ["before", "first", "middle", last, "after"],
                    cancellation.Token
                )
            )
            .Throws<OperationCanceledException>();

        await work.Session.AddEntry(new Label("more"));
        await unit.CommitAsync();
        await work.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("before,more,unit");
    }

    // The commit kept what the checkpoint held, so a rollback that said nothing would say that it was undone.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_checkpoint_is_not_rolled_back_after_its_transaction(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var transaction = await session.BeginTransactionAsync();
        await using var checkpoint = await session.BeginCheckpointAsync();
        await session.AddEntry(new Label("inside"));
        await transaction.CommitAsync();

        await Assert
            .That(async () => await checkpoint.RollbackAsync())
            .Throws<InvalidOperationException>();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("inside");
    }

    // As 051 has it: what cannot be undone alone ends the whole transaction of the application, with nothing saved.
    [Test]
    public async Task A_checkpoint_that_cannot_be_rolled_back_keeps_nothing()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var theirs = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, theirs);
        await session.AddEntry(new Label("earlier"));
        await using var unit = await session.JoinOrBeginTransactionAsync();
        var checkpoint = await session.BeginCheckpointAsync();
        await session.AddEntry(new Label("inside"));

        await using (var command = new NpgsqlCommand("SELECT 1", connection, theirs))
        {
            // PostgreSQL takes no rollback while a reader of the application runs.
            await using var reader = await command.ExecuteReaderAsync();
            await checkpoint.DisposeAsync();
        }

        await Assert.That(connection.State).IsEqualTo(System.Data.ConnectionState.Closed);

        await Assert.That(async () => await unit.CommitAsync()).Throws<InvalidOperationException>();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    [Test]
    public async Task A_checkpoint_is_refused_before_anything_is_sent()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();
        relay.CountTrips();

        await Assert
            .That(async () => await PlaceAsync(session, Checkpoint, Positions))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.BeginCheckpointAsync())
            .Throws<InvalidOperationException>();

        await Assert.That(relay.Trips).IsEqualTo(0);
    }

    [Test]
    public async Task The_round_trips_of_a_block_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();

        // BEGIN with the statements, and COMMIT after the answers.
        relay.CountTrips();
        await session.TwoBlocks(new Label("a"), new Label("b"), new Label("i"));
        var alone = relay.Trips;

        // Two statements without a block: one batch, and nothing around it.
        relay.CountTrips();
        await session.PlaceWithoutABlock(new Label("c"), new Label("d"));
        var without = relay.Trips;

        await using var transaction = await session.BeginTransactionAsync();
        await session.AddEntry(new Label("opens"));

        relay.CountTrips();
        await session.TwoBlocks(new Label("e"), new Label("f"), new Label("j"));
        var joined = relay.Trips;

        // SAVEPOINT with the statements; RELEASE travels with the next statement or COMMIT.
        relay.CountTrips();
        await session.CheckpointAlone(new Label("g"), new Label("h"));
        var checkpoint = relay.Trips;

        await Assert.That((alone, without, joined, checkpoint)).IsEqualTo((4, 1, 2, 1));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_log_shows_the_savepoints_that_are_sent(string provider)
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        await session.AddEntry(new Label("taken"));
        log.Clear();

        await session.CheckpointAlone(new Label("a"), new Label("b"));
        var released = Events(log);
        log.Clear();

        await Assert
            .That(async () => await session.CheckpointAlone(new Label("c"), new Label("taken")))
            .Throws<DbException>();

        var rolledBack = Events(log);

        await Assert.That(released.First()).IsEqualTo(SqlLogEvents.SavepointSet);
        await Assert.That(released.Last()).IsEqualTo(SqlLogEvents.SavepointReleased);
        await Assert.That(rolledBack.First()).IsEqualTo(SqlLogEvents.SavepointSet);
        await Assert.That(rolledBack.Last()).IsEqualTo(SqlLogEvents.SavepointRolledBack);
    }

    // SQLite ends the transaction with the statement, and the savepoint with it: nothing is left to commit.
    [Test]
    [Arguments(Caller.Session)]
    [Arguments(Caller.Application)]
    public async Task A_checkpoint_whose_transaction_SQLite_rolled_back_keeps_nothing(Caller caller)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await ExecuteAsync(
            harness,
            "sqlite",
            """
            CREATE TRIGGER "atomics.ends" BEFORE INSERT ON "atomics.entry" WHEN NEW."label" = 'ends'
            BEGIN SELECT RAISE(ROLLBACK, 'ends'); END
            """
        );

        await using var work = await Work.StartAsync(harness, caller);
        await work.Session.AddEntry(new Label("earlier"));

        await Assert
            .That(async () =>
                await work.Session.CheckpointAlone(new Label("first"), new Label("ends"))
            )
            .Throws<SqliteException>();

        await Assert
            .That(async () => await work.Session.AddEntry(new Label("more")))
            .Throws<InvalidOperationException>();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    private static bool IsRefused(string mode, Caller caller) =>
        mode == Checkpoint && caller == Caller.None;

    private static (string Outcome, string Kept) Expected(
        string provider,
        string mode,
        Caller caller,
        string kind,
        string position,
        string? seeded
    )
    {
        var inBlock = InBlock.Contains(position);

        string[] written = position switch
        {
            "before" => [],
            "after" => ["before", "first", "middle", "last"],
            _ => ["before"],
        };

        var (outcome, kept) = (caller, inBlock) switch
        {
            (Caller.None, _) => ("done", written),
            (Caller.Session, true) when mode == Checkpoint => ("done", [.. written, "more"]),
            (Caller.Session, true) => ("refused", Array.Empty<string>()),
            (Caller.Application, true) => ("done", [.. written, "more"]),
            // A statement outside of a block: Goodb forbids the commit of a transaction of the session, whoever found the
            // failure, and PostgreSQL lets nothing more be done after one that the database refused.
            (Caller.Session, false) => ("refused", []),
            (Caller.Application, false) when kind == "duplicate" && provider == "postgres" => (
                "refused",
                []
            ),
            _ => ("done", [.. written, "more"]),
        };

        return (
            outcome,
            string.Join(
                ",",
                kept.Concat(seeded is null ? [] : [seeded]).Order(StringComparer.Ordinal)
            )
        );
    }

    private static Task<Entry> PlaceAsync(
        ISession session,
        string mode,
        IReadOnlyList<string> labels,
        CancellationToken cancellationToken = default
    )
    {
        var all = labels.Select(x => new Label(x)).ToArray();

        return mode == Checkpoint
            ? session
                .PlaceAtACheckpoint(all[0], all[1], all[2], all[3], all[4], cancellationToken)
                .AsTask()
            : session.Place(all[0], all[1], all[2], all[3], all[4], cancellationToken).AsTask();
    }

    private static async Task<string> KeptAsync(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        var labels = await session.Labels().ToListAsync();

        return string.Join(",", labels.Select(x => x.Label.Text).Order(StringComparer.Ordinal));
    }

    // A trigger that makes an insert of a 'suppressed-…' label give no row.
    private static Task SuppressAsync(ProviderHarness harness, string provider) =>
        ExecuteAsync(
            harness,
            provider,
            provider == "postgres"
                ? """
                CREATE FUNCTION atomics.suppress() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF NEW.label LIKE 'suppressed-%' THEN RETURN NULL; END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER suppress BEFORE INSERT ON atomics.entry
                FOR EACH ROW EXECUTE FUNCTION atomics.suppress()
                """
                : """
                CREATE TRIGGER "atomics.suppress" BEFORE INSERT ON "atomics.entry"
                WHEN NEW."label" LIKE 'suppressed-%' BEGIN SELECT RAISE(IGNORE); END
                """
        );

    private static async Task ExecuteAsync(ProviderHarness harness, string provider, string sql)
    {
        await using DbConnection connection =
            provider == "postgres"
                ? new NpgsqlConnection(harness.ConnectionString)
                : new SqliteConnection(harness.ConnectionString);

        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    // On PostgreSQL the statement waits for another transaction that holds the label, and the token ends the wait. SQLite
    // lets one transaction write at a time, so there the token is cancelled while a row is read.
    private static async Task<Blocker?> BlockerAsync(
        ProviderHarness harness,
        string provider,
        string label,
        CancellationTokenSource cancellation
    )
    {
        if (provider != "postgres")
        {
            return null;
        }

        var other = await harness.Factory.OpenSessionAsync();
        var transaction = await other.BeginTransactionAsync();
        await other.AddEntry(new Label(label));
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(700));

        return new Blocker(other, transaction);
    }

    private static List<int> Events(RecordedLog log) => [.. log.Entries.Select(x => x.Event.Id)];

    private sealed class Blocker(ISession session, ISessionTransaction transaction)
        : IAsyncDisposable
    {
        public ValueTask RollbackAsync() => transaction.RollbackAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await session.DisposeAsync();
        }
    }

    /// <summary>A session without a transaction, in one of its own, or in one of the application.</summary>
    private sealed class Work : IAsyncDisposable
    {
        private readonly DbConnection? _connection;
        private readonly DbTransaction? _theirs;
        private readonly ISessionTransaction? _own;

        private Work(
            ISession session,
            ISessionTransaction? own,
            DbConnection? connection,
            DbTransaction? theirs
        )
        {
            Session = session;
            _own = own;
            _connection = connection;
            _theirs = theirs;
        }

        public ISession Session { get; }

        public static async Task<Work> StartAsync(ProviderHarness harness, Caller caller)
        {
            if (caller == Caller.Application)
            {
                return await OverConnectionAsync(harness);
            }

            var session = await harness.Factory.OpenSessionAsync();

            var own = caller == Caller.Session ? await session.BeginTransactionAsync() : null;

            return new Work(session, own, connection: null, theirs: null);
        }

        public async Task CommitAsync()
        {
            if (_own is not null)
            {
                await _own.CommitAsync();
            }

            if (_theirs is not null)
            {
                await _theirs.CommitAsync();
            }
        }

        /// <summary>
        /// Writes one more entry and commits, after a failure: "refused" where the transaction keeps nothing.
        /// </summary>
        public async Task<string> FinishAsync()
        {
            try
            {
                if (_own is null && _theirs is null)
                {
                    return "done";
                }

                await Session.AddEntry(new Label("more"));
                await CommitAsync();

                return "done";
            }
            catch (Exception x) when (x is DbException or InvalidOperationException)
            {
                // Ended at once: its locks would keep others from reading.
                await RollbackAsync();

                return "refused";
            }
        }

        private async Task RollbackAsync()
        {
            if (_own is not null)
            {
                await _own.DisposeAsync();
            }

            if (_theirs is not null)
            {
                await _theirs.RollbackAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_own is not null)
            {
                await _own.DisposeAsync();
            }

            await Session.DisposeAsync();

            if (_theirs is not null)
            {
                await _theirs.DisposeAsync();
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
            }
        }

        private static async Task<Work> OverConnectionAsync(ProviderHarness harness)
        {
            if (harness.ConnectionString.StartsWith("Data Source=", StringComparison.Ordinal))
            {
                var lite = new SqliteConnection(harness.ConnectionString);
                await lite.OpenAsync();
                var unit = (SqliteTransaction)await lite.BeginTransactionAsync();

                return new Work(GoodbSqlite.CreateSession(lite, unit), null, lite, unit);
            }

            var connection = new NpgsqlConnection(harness.ConnectionString);
            await connection.OpenAsync();
            var transaction = await connection.BeginTransactionAsync();

            return new Work(
                GoodbPostgres.CreateSession(connection, transaction),
                null,
                connection,
                transaction
            );
        }
    }
}
