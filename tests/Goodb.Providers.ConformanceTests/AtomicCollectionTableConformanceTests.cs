using System.Data.Common;
using System.Linq;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Rack;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A command over a collection with a table (048) takes several statements: a block <c>atomic</c> (070) is what makes the
/// owner and its items all or nothing.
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

    // Goodb opens no transaction that nobody asked for.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_a_block_the_owner_stays(string provider)
    {
        await using var harness = await WithoutStepsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddProductWithoutABlock(1, "chair", ["cut"]))
            .Throws<DbException>();

        await Assert.That(await OwnersAsync(harness, provider)).IsEqualTo(1L);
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
        await session.AddProductWithoutABlock(2, "chair", ["cut", "glue"]);
        var without = relay.Trips;

        // BEGIN goes with the owner, and COMMIT after the items.
        relay.CountTrips();
        await session.AddProductInABlock(3, "table", ["cut", "glue"]);
        var inBlock = relay.Trips;

        await Assert.That((without, inBlock)).IsEqualTo((2, 3));
    }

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
        await using DbConnection connection =
            provider == "postgres"
                ? new NpgsqlConnection(harness.ConnectionString)
                : new SqliteConnection(harness.ConnectionString);

        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return await command.ExecuteScalarAsync();
    }
}
