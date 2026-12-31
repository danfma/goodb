using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Rack;
using Goodb.Providers.ConformanceTests.Schema.TablePairs;
using Goodb.UserTypes.Domain;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A collection with a table (048) beside missing values (052), a generated key of a type of the application
/// (045) and row locks (059).</summary>
public sealed class CollectionTableLaterFeatureConformanceTests
{
    private const string LockNotAvailable = "55P03";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_optional_member_of_an_item_is_written_and_asked_for_as_missing(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var without = new Address("Main", 1, null);
        var with = new Address("Side", 2, "100");

        await session.AddFullCustomer(1, [without], new Dictionary<string, Address>());
        await session.AddFullCustomer(2, [with], new Dictionary<string, Address>());
        await session.AddCustomer(3);
        await session.SetPlace(3, "home", without);

        var missing = await session.CustomersWithoutZip().ToListAsync();
        var another = await session.CustomersWithAnotherZip("200").ToListAsync();

        await Assert.That(missing.Select(x => x.Id)).IsEquivalentTo([1L]);
        await Assert.That(another.Select(x => x.Id)).IsEquivalentTo([2L]);
        await Assert
            .That((await session.CustomersAt(without).ToListAsync()).Select(x => x.Id))
            .IsEquivalentTo([1L]);

        var placed = (await session.CustomerAddresses(3).ToListAsync()).Single();

        await Assert.That(placed.Places["home"].Zip).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_generated_key_of_a_type_of_the_application_holds_its_collections(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        UserId first = (await session.AddBinder("one", new HashSet<string> { "a" }, ["s"])).Id;
        await session.AddTaggedBinder("two", "made");
        await session.TagBinder(first, "b");

        var binders = await session.Binders().ToListAsync();

        await Assert.That(binders[0].Id).IsEqualTo(first);
        await Assert.That(binders[0].Tags.Order()).IsEquivalentTo(["a", "b"]);
        await Assert.That(binders[0].Steps).IsEquivalentTo(["s", "b"]);
        await Assert.That(binders[1].Id).IsNotEqualTo(first);
        await Assert.That(binders[1].Tags).IsEquivalentTo(["made"]);

        await session.DropBinder(first);

        var table = provider == "postgres" ? "table_pairs.binder_tags" : "binder_tags";

        await Assert
            .That(await harness.RowsAsync($"SELECT value FROM {table}"))
            .IsEquivalentTo(["made"]);
        await Assert.That((await session.Binders().ToListAsync()).Count).IsEqualTo(1);
    }

    // The row of the owner has no column to write, and a name that let gives its collection reads the table.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_owner_of_nothing_but_a_generated_key_is_inserted_with_its_items(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = (await session.NewBasket(new HashSet<string> { "a", "b" })).Id;
        var second = (await session.NewBasket(new HashSet<string>())).Id;

        var found = (await session.BasketsWith("b").ToListAsync()).Single();

        await Assert.That(second).IsNotEqualTo(first);
        await Assert.That(found.Id).IsEqualTo(first);
        await Assert.That(found.Tags.Order()).IsEquivalentTo(["a", "b"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_is_looked_for_in_a_table_as_one_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddDial(1, 5, new HashSet<bool> { true });
        await session.AddDial(2, 20, new HashSet<bool> { false });
        await session.AddDial(3, 5, new HashSet<bool> { false });

        var found = await session.DialsInRange().ToListAsync();

        await Assert.That(found.Select(x => x.Id)).IsEquivalentTo([1, 2]);
    }

    [Test]
    public async Task A_lock_holds_the_owner_of_the_collections_that_are_read_with_it()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var holder = await harness.Factory.OpenSessionAsync();
        await holder.AddFilledProduct(
            1,
            "chair",
            new Dictionary<string, string> { ["en"] = "Chair" },
            new HashSet<string> { "wood" },
            ["cut"]
        );

        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();
        await caller.ExecuteAsync("SET LOCAL lock_timeout = '300ms'");
        await using var other = caller.Session();

        await using var transaction = await holder.BeginTransactionAsync();
        var product = (await holder.ProductValuesLocked(1).ToListAsync()).Single();

        await Assert.That(product.Tags).IsEquivalentTo(["wood"]);
        await Assert.That(product.Titles["en"]).IsEqualTo("Chair");
        await Assert.That(product.Steps).IsEquivalentTo(["cut"]);

        // A write of the items alone locks the owner first, so it waits for the reader.
        var refused = await Assert
            .That(async () => await other.TagProduct(1, "oak"))
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(LockNotAvailable);
        await transaction.CommitAsync();
    }

    [Test]
    public async Task A_lock_beside_a_search_of_a_collection_is_refused_where_it_is_held()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var holder = await harness.Factory.OpenSessionAsync();
        await holder.AddFilledProduct(
            1,
            "chair",
            new Dictionary<string, string>(),
            new HashSet<string> { "wood" },
            []
        );

        await using var other = await harness.Factory.OpenSessionAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using var second = await other.BeginTransactionAsync();

        var held = await holder.ProductsTaggedLocked("wood").ToListAsync();

        await Assert.That(held.Single().Tags).IsEquivalentTo(["wood"]);

        var refused = await Assert
            .That(async () => await other.ProductsTaggedLocked("wood").ToListAsync())
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task SQLite_refuses_a_lock_beside_a_collection()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.ProductValuesLocked(1).ToListAsync())
            .Throws<NotSupportedException>();
    }
}
