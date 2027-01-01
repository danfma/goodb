using System.Data;
using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Goodb.Providers.ConformanceTests.Schema.ColumnTypes;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A transaction with an isolation level, and one for reading alone (119), on PostgreSQL and SQLite.</summary>
[Arguments(false)]
[Arguments(true)]
public sealed class TransactionOptionsConformanceTests(bool logged)
{
    private const int Busy = 5;
    private const int ReadOnly = 8;

    private static readonly SessionTransactionOptions Reading = new() { IsReadOnly = true };

    private static AdmittedStatement Restock =>
        new(new SqlStatement("UPDATE \"catalog.widget\" SET quantity = 7"));

    public enum Write
    {
        Counted,
        Returning,
        Insert,
        Atomic,
    }

    public enum Ending
    {
        Committed,
        RolledBack,
        WithTheSession,
        AfterARefusedWrite,
    }

    [Test]
    [Arguments(null, false, 2)]
    [Arguments(null, true, 2)]
    [Arguments(IsolationLevel.ReadCommitted, false, 2)]
    [Arguments(IsolationLevel.ReadCommitted, true, 2)]
    [Arguments(IsolationLevel.RepeatableRead, false, 1)]
    [Arguments(IsolationLevel.RepeatableRead, true, 1)]
    [Arguments(IsolationLevel.Serializable, false, 1)]
    [Arguments(IsolationLevel.Serializable, true, 1)]
    public async Task On_PostgreSQL_the_level_says_whether_a_second_read_sees_what_another_session_wrote(
        IsolationLevel? level,
        bool isReadOnly,
        int second
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        var id = await WidgetAsync(harness.Factory);
        await using var reader = await harness.Factory.OpenSessionAsync();
        await using var writer = await harness.Factory.OpenSessionAsync();

        await using var transaction = await reader.BeginTransactionAsync(
            new SessionTransactionOptions { Isolation = level, IsReadOnly = isReadOnly }
        );

        var before = await QuantityAsync(reader, id);
        await writer.SetWidgetQuantity(id, 2);
        var after = await QuantityAsync(reader, id);
        await transaction.CommitAsync();

        await Assert.That((before, after)).IsEqualTo((1, second));
        await Assert.That(await QuantityAsync(reader, id)).IsEqualTo(2);
    }

    [Test]
    [Arguments(null)]
    [Arguments(IsolationLevel.ReadCommitted)]
    [Arguments(IsolationLevel.RepeatableRead)]
    [Arguments(IsolationLevel.Serializable)]
    public async Task On_SQLite_a_reading_transaction_sees_one_moment_while_another_session_writes(
        IsolationLevel? level
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync(
            "Default Timeout=5",
            logged
        );

        await WriteAheadAsync(database);
        var id = await WidgetAsync(database.Factory);
        await using var reader = await database.Factory.OpenSessionAsync();
        await using var writer = await database.Factory.OpenSessionAsync();

        await using var transaction = await reader.BeginTransactionAsync(
            new SessionTransactionOptions { Isolation = level, IsReadOnly = true }
        );

        var before = await QuantityAsync(reader, id);
        await writer.SetWidgetQuantity(id, 2);
        var after = await QuantityAsync(reader, id);
        await transaction.CommitAsync();

        await Assert.That((before, after)).IsEqualTo((1, 1));
        await Assert.That(await QuantityAsync(reader, id)).IsEqualTo(2);
    }

    [Test]
    [Arguments(IsolationLevel.ReadCommitted)]
    [Arguments(IsolationLevel.RepeatableRead)]
    [Arguments(IsolationLevel.Serializable)]
    public async Task On_SQLite_a_transaction_that_may_write_keeps_the_other_writers_waiting(
        IsolationLevel level
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync(
            "Default Timeout=1",
            logged
        );

        var id = await WidgetAsync(database.Factory);
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();
        var options = new SessionTransactionOptions { Isolation = level };

        await using (var transaction = await first.BeginTransactionAsync(options))
        {
            await Assert.That(await QuantityAsync(first, id)).IsEqualTo(1);

            var refusal = await Assert
                .That(async () => await second.BeginTransactionAsync(options))
                .Throws<SqliteException>();

            await Assert.That(refusal!.SqliteErrorCode).IsEqualTo(Busy);
            await first.SetWidgetQuantity(id, 2);
            await transaction.CommitAsync();
        }

        await Assert.That(await QuantityAsync(second, id)).IsEqualTo(2);
    }

    [Test]
    public async Task On_SQLite_a_reading_transaction_waits_for_no_writer()
    {
        await using var database = await SqliteFileDatabase.CreateAsync(
            "Default Timeout=1",
            logged
        );

        var id = await WidgetAsync(database.Factory);
        await using var writer = await database.Factory.OpenSessionAsync();
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();

        await using var writing = await writer.BeginTransactionAsync();
        await writer.SetWidgetQuantity(id, 2);

        await using (await first.BeginTransactionAsync(Reading))
        await using (await second.BeginTransactionAsync(Reading))
        {
            await Assert.That(await QuantityAsync(first, id)).IsEqualTo(1);
            await Assert.That(await QuantityAsync(second, id)).IsEqualTo(1);
        }

        await writing.CommitAsync();
        await Assert.That(await QuantityAsync(first, id)).IsEqualTo(2);
    }

    [Test]
    [MatrixDataSource]
    public async Task A_write_in_a_transaction_for_reading_alone_is_refused(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] Write write
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync(Reading))
        {
            await Assert.That(await QuantityAsync(session, id)).IsEqualTo(1);
            await AssertRefusedAsync(() => WriteAsync(session, write, id));

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await QuantityAsync(session, id)).IsEqualTo(1);
        await WriteAsync(session, write, id);
    }

    [Test]
    public async Task A_query_that_locks_rows_is_refused_in_a_transaction_for_reading_alone()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync(Reading);

        await AssertRefusedAsync(async () =>
            await session.NoteLockedById(Guid.NewGuid()).ToListAsync()
        );
    }

    // In a file, since a database in memory has no pool.
    [Test]
    [Arguments(Ending.Committed)]
    [Arguments(Ending.RolledBack)]
    [Arguments(Ending.WithTheSession)]
    [Arguments(Ending.AfterARefusedWrite)]
    public async Task A_SQLite_connection_goes_back_to_the_pool_able_to_write(Ending ending)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = await WidgetAsync(database.Factory);

        await using (var db = await database.DataSource.OpenAsync())
        {
            await db.BeginAsync(Reading);
            await Assert.That(await RefusesWritesAsync(db)).IsTrue();
            await EndAsync(db, ending);
        }

        await using (var next = await database.DataSource.OpenAsync())
        {
            await Assert.That(await RefusesWritesAsync(next)).IsFalse();
            await Assert.That(await next.ExecuteAsync(Restock)).IsEqualTo(1);
        }

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_session_writes_again_after_it_read_alone(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var reading = await session.BeginTransactionAsync(Reading))
        {
            await reading.CommitAsync();
        }

        await session.SetWidgetQuantity(id, 2);

        await using (var writing = await session.BeginTransactionAsync())
        {
            await session.SetWidgetQuantity(id, 3);
            await writing.CommitAsync();
        }

        await Assert.That(await QuantityAsync(session, id)).IsEqualTo(3);
    }

    // Both read the two rows and each writes the one that the other read: no order of the two gives that.
    [Test]
    public async Task Serializable_on_PostgreSQL_refuses_one_of_two_that_conflict()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        var (left, right) = (Guid.NewGuid(), Guid.NewGuid());
        var options = new SessionTransactionOptions { Isolation = IsolationLevel.Serializable };
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await first.CreateWidget(left, "pair", 1);
        await first.CreateWidget(right, "pair", 1);

        await using (var one = await first.BeginTransactionAsync(options))
        await using (var other = await second.BeginTransactionAsync(options))
        {
            await first.WidgetsByName("pair").ToListAsync();
            await second.WidgetsByName("pair").ToListAsync();
            await first.SetWidgetQuantity(left, 2);
            await second.SetWidgetQuantity(right, 2);
            await one.CommitAsync();

            var refusal = await Assert
                .That(async () => await other.CommitAsync())
                .Throws<PostgresException>();

            await Assert.That(refusal!.SqlState).IsEqualTo(PostgresErrorCodes.SerializationFailure);
        }

        await Assert.That(await QuantityAsync(second, left)).IsEqualTo(2);
        await Assert.That(await QuantityAsync(second, right)).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task The_values_of_the_session_and_its_policies_hold_inside(bool isReadOnly)
    {
        await using var school = await IsolatedSchool.CreateAsync(
            RecordedLog.PostgreSqlWhen(logged)
        );

        await school.SeedAsync();

        await using (var session = await school.OpenAsync(IsolatedSchool.North))
        {
            await using var transaction = await session.BeginTransactionAsync(
                new SessionTransactionOptions
                {
                    Isolation = IsolationLevel.RepeatableRead,
                    IsReadOnly = isReadOnly,
                }
            );

            var all = await session.IsolatedPupils().ToListAsync();
            var bySession = await session.IsolatedPupilsOfSession().ToListAsync();

            await Assert.That(all.Single().Id).IsEqualTo(1);
            await Assert.That(bySession.Single().Id).IsEqualTo(1);

            if (isReadOnly)
            {
                await AssertRefusedAsync(async () => await session.IsolatedRename(1, "first"));
            }
            else
            {
                await Assert.That(await session.IsolatedRename(101, "taken")).IsEqualTo(0);
                await Assert.That(await session.IsolatedRename(1, "first")).IsEqualTo(1);
                await transaction.CommitAsync();
            }
        }

        // The pool has one connection, so this is the same one.
        await using var south = await school.OpenAsync(IsolatedSchool.South);
        await Assert.That(await south.IsolatedRename(101, "again")).IsEqualTo(1);
        await Assert.That((await south.IsolatedPupils().ToListAsync()).Single().Id).IsEqualTo(101);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_savepoint_inside_is_undone_alone(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (
            var transaction = await session.BeginTransactionAsync(
                new SessionTransactionOptions { Isolation = IsolationLevel.Serializable }
            )
        )
        {
            await session.SetWidgetQuantity(id, 2);

            await using (await session.BeginCheckpointAsync())
            {
                await session.SetWidgetQuantity(id, 3);
            }

            await Assert.That(await QuantityAsync(session, id)).IsEqualTo(2);
            await transaction.CommitAsync();
        }

        await Assert.That(await QuantityAsync(session, id)).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_refused_in_a_savepoint_leaves_the_reading_to_go_on(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync(Reading);

        await using (await session.BeginCheckpointAsync())
        {
            await AssertRefusedAsync(async () => await session.SetWidgetQuantity(id, 2));
        }

        await AssertRefusedAfterASavepointAsync(session, id);
        await Assert.That(await QuantityAsync(session, id)).IsEqualTo(1);

        await using (var joined = await session.JoinOrBeginTransactionAsync())
        {
            await Assert.That(await QuantityAsync(session, id)).IsEqualTo(1);
            await joined.CommitAsync();
        }

        await transaction.CommitAsync();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_session_over_a_transaction_of_the_caller_takes_no_options(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();

        var refusal = await Assert
            .That(async () => await session.BeginTransactionAsync(Reading))
            .Throws<InvalidOperationException>();

        await Assert.That(refusal!.Message).Contains("already has the transaction");
        await session.CreateWidget(id, "after", 1);
        await caller.CommitAsync();

        await using var reader = await harness.Factory.OpenSessionAsync();
        await Assert.That(await QuantityAsync(reader, id)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Over_a_connection_of_the_caller_it_ends_with_the_session(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var id = await WidgetAsync(harness.Factory);
        await using var caller = await Caller.ConnectAsync(harness, provider);

        await using (var session = caller.Session())
        {
            await session.BeginTransactionAsync(Reading);
            await Assert.That(await QuantityAsync(session, id)).IsEqualTo(1);
            await AssertRefusedAsync(async () => await session.SetWidgetQuantity(id, 2));
        }

        await caller.NoteAsync("after");
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(1);
    }

    // Closed first, the connection is in the pool again before the session could leave it as it was.
    [Test]
    public async Task A_SQLite_connection_closed_before_its_session_refuses_no_write_to_who_takes_it_next()
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = await WidgetAsync(database.Factory);

        await using (var connection = new SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var session = GoodbSqlite.CreateSession(connection);
            await session.BeginTransactionAsync(Reading);
            await connection.CloseAsync();
        }

        await using var next = new SqliteConnection(database.ConnectionString);
        await next.OpenAsync();
        await using var later = GoodbSqlite.CreateSession(next);
        await later.SetWidgetQuantity(id, 2);

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_default_token_alone_begins_a_transaction_without_options(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync(default))
        {
            await session.SetWidgetQuantity(id, 2);
            await transaction.CommitAsync();
        }

        await Assert.That(await QuantityAsync(session, id)).IsEqualTo(2);
    }

    // A transaction that was left begun would say at its commit that it was lost.
    [Test]
    public async Task A_PostgreSQL_transaction_that_could_not_be_made_to_refuse_writes_is_not_begun()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using var source = GoodbPostgres.CreateDataSource(
            harness.ConnectionString,
            RecordedLog.PostgreSqlWhen(logged)
        );

        await using var db = await source.OpenAsync();

        var backend = await db.QueryListAsync(
            new AdmittedStatement(new SqlStatement("SELECT pg_backend_pid()")),
            static reader => reader.GetValue<int>(0)
        );

        await harness.RowsAsync($"SELECT pg_terminate_backend({backend.Single()}, 5000)::text");

        await Assert.That(async () => await db.BeginAsync(Reading)).Throws<NpgsqlException>();
        await db.CommitAsync();
    }

    [Test]
    public async Task A_SQLite_connection_that_the_caller_made_refuse_writes_still_does()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.ExecuteAsync("PRAGMA query_only = ON");

        await using (var session = caller.Session())
        {
            await using var transaction = await session.BeginTransactionAsync(Reading);
            await transaction.CommitAsync();
        }

        await Assert.That(await caller.ScalarAsync("PRAGMA query_only")).IsEqualTo(1L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_second_transaction_is_refused_with_options_too(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () => await session.BeginTransactionAsync(Reading))
                .Throws<InvalidOperationException>();

            await session.SetWidgetQuantity(id, 2);
            await transaction.CommitAsync();
        }

        await Assert.That(await QuantityAsync(session, id)).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_cancelled_begin_leaves_the_session_as_it_was(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = await WidgetAsync(harness.Factory);
        await using var session = await harness.Factory.OpenSessionAsync();
        var cancelled = new CancellationToken(canceled: true);

        await Assert
            .That(async () => await session.BeginTransactionAsync(Reading, cancelled))
            .Throws<OperationCanceledException>();

        await session.SetWidgetQuantity(id, 2);

        await using (var transaction = await session.BeginTransactionAsync(Reading))
        {
            await Assert.That(await QuantityAsync(session, id)).IsEqualTo(2);
            await transaction.CommitAsync();
        }
    }

    [Test]
    [Arguments(null, false, 1)]
    [Arguments(IsolationLevel.ReadCommitted, false, 1)]
    [Arguments(IsolationLevel.RepeatableRead, false, 1)]
    [Arguments(IsolationLevel.Serializable, false, 1)]
    [Arguments(null, true, 2)]
    [Arguments(IsolationLevel.RepeatableRead, true, 2)]
    public async Task On_PostgreSQL_only_reading_alone_has_a_round_trip_more(
        IsolationLevel? level,
        bool isReadOnly,
        int expected
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString),
            RecordedLog.PostgreSqlWhen(logged)
        );

        await using var session = await factory.OpenSessionAsync();
        await QuantityAsync(session, Guid.NewGuid());

        relay.CountTrips();
        await ReadAsync(session, await session.BeginTransactionAsync());
        var without = relay.Trips;

        relay.CountTrips();

        await ReadAsync(
            session,
            await session.BeginTransactionAsync(
                new SessionTransactionOptions { Isolation = level, IsReadOnly = isReadOnly }
            )
        );

        // The commit is the other one.
        await Assert.That((without, relay.Trips)).IsEqualTo((2, expected + 1));
    }

    [Test]
    public async Task A_PostgreSQL_session_disposed_while_it_begins_gives_its_connection_back()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var id = await WidgetAsync(harness.Factory);
        await using var relay = StallingRelay.To(harness.ConnectionString);

        var connectionString = new NpgsqlConnectionStringBuilder(
            relay.Through(harness.ConnectionString)
        )
        {
            MaxPoolSize = 1,
        }.ConnectionString;

        await using var factory = GoodbPostgres.CreateSessionFactory(
            connectionString,
            RecordedLog.PostgreSqlWhen(logged)
        );

        var session = await factory.OpenSessionAsync();
        relay.Stall();
        var beginning = session.BeginTransactionAsync(Reading).AsTask();
        await session.DisposeAsync();
        relay.Resume();
        await beginning;

        await using var next = await factory.OpenSessionAsync();
        await next.SetWidgetQuantity(id, 2);
        await Assert.That(await QuantityAsync(next, id)).IsEqualTo(2);
    }

    private static async Task ReadAsync(ISession session, ISessionTransaction transaction)
    {
        await using (transaction)
        {
            await QuantityAsync(session, Guid.NewGuid());
            await transaction.CommitAsync();
        }
    }

    private static async Task AssertRefusedAfterASavepointAsync(ISession session, Guid id)
    {
        await using var checkpoint = await session.BeginCheckpointAsync();
        await AssertRefusedAsync(async () => await session.SetWidgetQuantity(id, 3));
    }

    private static async Task AssertRefusedAsync(Func<Task> write)
    {
        var refusal = await Assert.That(write).Throws<DbException>();

        var isReadOnly = refusal switch
        {
            PostgresException postgres => postgres.SqlState
                == PostgresErrorCodes.ReadOnlySqlTransaction,
            SqliteException sqlite => sqlite.SqliteErrorCode == ReadOnly,
            _ => false,
        };

        await Assert.That(isReadOnly).IsTrue();
    }

    private static async Task WriteAsync(ISession session, Write write, Guid id)
    {
        switch (write)
        {
            case Write.Counted:
                await session.SetWidgetQuantity(id, 2);
                break;

            case Write.Returning:
                await session.RestockWidget(id, 2);
                break;

            case Write.Insert:
                await session.CreateWidget(Guid.NewGuid(), "new", 2);
                break;

            case Write.Atomic:
                await session.CreateAuthorWithArticle(Guid.NewGuid(), "a", Guid.NewGuid(), "t");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(write));
        }
    }

    private static async Task EndAsync(IDbSession db, Ending ending)
    {
        switch (ending)
        {
            case Ending.Committed:
                await db.CommitAsync();
                break;

            case Ending.RolledBack:
                await db.RollbackAsync();
                break;

            case Ending.AfterARefusedWrite:
                await AssertRefusedAsync(async () => await db.ExecuteAsync(Restock));
                await db.RollbackAsync();
                break;

            case Ending.WithTheSession:
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(ending));
        }
    }

    private static async Task<bool> RefusesWritesAsync(IDbSession db)
    {
        var rows = await db.QueryListAsync(
            new AdmittedStatement(new SqlStatement("PRAGMA query_only")),
            static reader => reader.GetValue<int>(0)
        );

        return rows.Single() == 1;
    }

    private static async Task WriteAheadAsync(SqliteFileDatabase database)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = WAL";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> WidgetAsync(ISessionFactory factory)
    {
        var id = Guid.NewGuid();
        await using var session = await factory.OpenSessionAsync();
        await session.CreateWidget(id, "first", 1);

        return id;
    }

    private static async Task<int?> QuantityAsync(ISession session, Guid id) =>
        (await session.GetAsync(new WidgetKey(id)))?.Quantity;
}
