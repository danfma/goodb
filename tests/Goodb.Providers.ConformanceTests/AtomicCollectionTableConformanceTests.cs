using System.Data.Common;
using System.Linq;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Rack;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A command over a collection with a table (048) takes several statements, and is all or nothing by itself: a block
/// <c>atomic</c> (070) is what makes several commands so.
/// </summary>
public sealed class AtomicCollectionTableConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_block_keeps_no_owner_without_its_items(string provider)
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddProductInABlock(1, "chair", ["cut"]))
            .Throws<DbException>();

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(0L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_checkpoint_undoes_the_owner_and_the_transaction_goes_on(string provider)
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.AddProductAtACheckpoint(1, "chair", ["cut"]))
            .Throws<DbException>();

        await session.AddProductWithoutABlock(2, "table", []);
        await session.AddProductWithoutABlock(3, "stool", []);
        await transaction.CommitAsync();

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(2L);
    }

    // That it takes several statements is of Goodb, and not of who wrote one command.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_a_block_a_command_keeps_no_owner_without_its_items(string provider)
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddProductWithoutABlock(1, "chair", ["cut"]))
            .Throws<DbException>();

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(0L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_a_block_the_command_before_one_that_failed_stays(string provider)
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddTwoProducts(1, [], 2, ["cut"]))
            .Throws<DbException>();

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(1L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Several_commands_over_collections_each_commit_their_own(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddTwoProducts(1, ["cut"], 2, ["glue"]);

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(2L);

        await Assert
            .That((await session.ProductsTagged("both").ToListAsync()).Single().Id)
            .IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_command_that_fails_forbids_the_commit_of_the_session(string provider)
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () => await session.AddProductWithoutABlock(1, "chair", ["cut"]))
                .Throws<DbException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(0L);
    }

    // In a transaction of the application the command is a savepoint (051), and undoes itself alone.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_command_that_fails_leaves_the_transaction_of_the_application(
        string provider
    )
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var connection = Connection(harness, provider);
        await connection.OpenAsync();
        await using var theirs = await connection.BeginTransactionAsync();
        await using var session = SessionOver(connection, theirs);

        await session.AddProductWithoutABlock(1, "table", []);

        await Assert
            .That(async () => await session.AddProductWithoutABlock(2, "chair", ["cut"]))
            .Throws<DbException>();

        await session.AddProductWithoutABlock(3, "stool", []);
        await theirs.CommitAsync();

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(2L);
    }

    [Test]
    public async Task The_round_trips_of_an_owner_and_its_items_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.AddProductWithoutABlock(1, "opens", ["cut"]);

        relay.CountTrips();
        // BEGIN goes with the owner, and COMMIT after the items.
        await session.AddProductWithoutABlock(2, "chair", ["cut", "glue"]);
        var without = relay.Trips;

        relay.CountTrips();
        await session.AddProductInABlock(3, "table", ["cut", "glue"]);
        var inBlock = relay.Trips;

        await using var transaction = await session.BeginTransactionAsync();
        await session.AddProductWithoutABlock(4, "begins", []);

        // Part of a transaction, it sends the owner and the items.
        relay.CountTrips();
        await session.AddProductWithoutABlock(5, "stool", ["cut", "glue"]);
        var inTransaction = relay.Trips;

        await Assert.That((without, inBlock, inTransaction)).IsEqualTo((3, 3, 2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Inside_a_transaction_or_a_block_a_command_opens_nothing(string provider)
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();

        log.Clear();
        await session.AddProductWithoutABlock(1, "alone", ["cut"]);
        var alone = Opened(log);

        log.Clear();
        await session.AddProductInABlock(2, "block", ["cut"]);
        var inBlock = Opened(log);

        await using var transaction = await session.BeginTransactionAsync();
        log.Clear();
        await session.AddProductWithoutABlock(3, "inside", ["cut"]);
        var inside = Opened(log);

        await Assert.That((alone, inBlock, inside)).IsEqualTo((1, 1, 0));
    }

    private static int Opened(RecordedLog log) =>
        log.Entries.Count(x =>
            x.Event.Id is SqlLogEvents.TransactionBegun or SqlLogEvents.SavepointSet
        );

    private static DbConnection Connection(ProviderHarness harness, string provider) =>
        provider == "postgres"
            ? new NpgsqlConnection(harness.ConnectionString)
            : new SqliteConnection(harness.ConnectionString);

    private static ISession SessionOver(DbConnection connection, DbTransaction transaction) =>
        connection is NpgsqlConnection postgres
            ? GoodbPostgres.CreateSession(postgres, (NpgsqlTransaction)transaction)
            : GoodbSqlite.CreateSession(
                (SqliteConnection)connection,
                (SqliteTransaction)transaction
            );

    // Every item of a list of steps is refused.
    private static async Task<ProviderHarness> WithoutStepsAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);

        await RunAsync(
            harness,
            provider,
            provider == "postgres"
                ? """
                CREATE FUNCTION rack.refuse() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'refused'; END $$;
                CREATE TRIGGER refuse BEFORE INSERT ON rack.product_steps
                FOR EACH ROW EXECUTE FUNCTION rack.refuse()
                """
                : """
                CREATE TRIGGER "refuse" BEFORE INSERT ON "product_steps"
                BEGIN SELECT RAISE(ABORT, 'refused'); END
                """
        );

        return harness;
    }

    private static Task<object?> OwnersAsync(ProviderHarness harness, string provider) =>
        RunAsync(
            harness,
            provider,
            provider == "postgres"
                ? "SELECT count(*) FROM rack.product"
                : """SELECT count(*) FROM "rack.product" """
        );

    private static async Task<object?> RunAsync(
        ProviderHarness harness,
        string provider,
        string sql
    )
    {
        await using var connection = Connection(harness, provider);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return await command.ExecuteScalarAsync();
    }
}
