using System.Linq;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Rack;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A collection with a table of its own (048) is written row by row, on both databases.</summary>
public sealed class CollectionTableWriteConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_writes_the_whole_of_each_collection(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddFilledProduct(
            1,
            "chair",
            new Dictionary<string, string> { ["en"] = "Chair", ["pt"] = "Cadeira" },
            new HashSet<string> { "wood", "brown" },
            ["cut", "glue", "cut"]
        );

        var product = await ProductOf(session, 1);

        await Assert.That(product.Titles["pt"]).IsEqualTo("Cadeira");
        await Assert.That(product.Tags.SetEquals(["wood", "brown"])).IsTrue();
        await Assert.That(string.Join(",", product.Steps)).IsEqualTo("cut,glue,cut");
    }

    // A statement that deleted and inserted the same key would fail on the key.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Replacing_the_whole_keeps_what_stays_and_drops_what_left(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var titled = await session.SetTitles(
            1,
            new Dictionary<string, string> { ["en"] = "Seat", ["fr"] = "Chaise" }
        );

        await session.SetTags(1, new HashSet<string> { "wood", "oak" });
        await session.SetSteps(1, ["cut", "paint"]);

        var product = await ProductOf(session, 1);

        await Assert.That(titled).IsEqualTo(1);
        await Assert.That(product.Titles.Count).IsEqualTo(2);
        await Assert.That(product.Titles["en"]).IsEqualTo("Seat");
        await Assert.That(product.Titles["fr"]).IsEqualTo("Chaise");
        await Assert.That(product.Tags.SetEquals(["wood", "oak"])).IsTrue();
        await Assert.That(string.Join(",", product.Steps)).IsEqualTo("cut,paint");

        await session.SetTitles(1, new Dictionary<string, string>());
        await session.SetTags(1, new HashSet<string>());
        await session.SetSteps(1, []);

        var emptied = await ProductOf(session, 1);

        await Assert.That(emptied.Titles.Count).IsEqualTo(0);
        await Assert.That(emptied.Tags.Count).IsEqualTo(0);
        await Assert.That(emptied.Steps.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Items_are_added_removed_and_set(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.SetTitle(1, "fr", "Chaise");
        await session.SetTitle(1, "en", "Seat");
        await session.RemoveTitle(1, "pt");
        await session.TagProduct(1, "wood");
        await session.TagProduct(1, "oak");
        await session.UntagProduct(1, new HashSet<string> { "brown" });
        await session.AddStep(1, "paint");
        await session.RemoveStep(1, "cut");
        await session.AddSteps(1, ["dry", "ship"]);

        var product = await ProductOf(session, 1);

        await Assert
            .That(string.Join(",", product.Titles.OrderBy(x => x.Key).Select(x => x.Value)))
            .IsEqualTo("Seat,Chaise");
        await Assert.That(product.Tags.SetEquals(["wood", "oak"])).IsTrue();
        await Assert.That(string.Join(",", product.Steps)).IsEqualTo("glue,paint,dry,ship");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Instants_and_entries_keyed_by_a_number_are_written(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var at = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

        await session.SeeProduct(1, at);

        var product = await ProductOf(session, 1);

        await Assert.That(product.Seen.Single()).IsEqualTo(at);
        await Assert.That(product.Prices[1]).IsEqualTo(2m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_change_of_a_collection_adds_one_to_the_version_of_its_owner(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var before = (await ProductOf(session, 1)).Version;

        var version = (await session.AddStep(1, "paint"))!.Value;
        var changed = await session.SetTagsAt(1, version, new HashSet<string> { "oak" });
        var stale = await session.SetTagsAt(1, version, new HashSet<string> { "pine" });

        var product = await ProductOf(session, 1);

        await Assert.That(version).IsEqualTo(before + 1);
        await Assert.That(changed).IsEqualTo(1);
        await Assert.That(stale).IsEqualTo(0);
        await Assert.That(product.Version).IsEqualTo(before + 2);
        await Assert.That(product.Tags.SetEquals(["oak"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_owner_that_does_not_exist_gets_no_rows(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.TagProduct(9, "oak");
        var rows = await harness.RowsAsync(
            $"SELECT count(*) FROM {Tags(provider)} WHERE value = 'oak'"
        );

        await Assert.That(written).IsEqualTo(0);
        await Assert.That(rows.Single()).IsEqualTo("0");
    }

    // The second append waits for the first, and so takes the position after it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Appends_of_two_sessions_to_one_list_both_stay(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();

        await using var transaction = await first.BeginTransactionAsync();
        await first.AddStep(1, "one");

        var waiting = Task.Run(async () => await second.AddStep(1, "two"));
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        var finishedBeforeTheCommit = waiting.IsCompleted;

        await transaction.CommitAsync();
        await waiting;

        var product = await ProductOf(first, 1);

        await Assert.That(finishedBeforeTheCommit).IsFalse();
        await Assert.That(string.Join(",", product.Steps)).IsEqualTo("cut,glue,cut,one,two");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_failed_write_leaves_the_owner_and_its_rows_as_they_were(string provider)
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var before = await ProductOf(session, 1);

        await Assert.That(async () => await session.SetSteps(1, ["kept", null!])).ThrowsException();

        var after = await ProductOf(session, 1);

        await Assert.That(after.Version).IsEqualTo(before.Version);
        await Assert.That(string.Join(",", after.Steps)).IsEqualTo("cut,glue,cut");
    }

    // In a transaction of the caller, what was written before the item is refused would stay.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_the_wrong_kind_is_refused_before_any_statement_runs(
        string provider
    )
    {
        await using var harness = await WithFilledProduct(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var before = await ProductOf(session, 1);

        await Assert
            .That(async () => await session.SeeProduct(1, new DateTime(2026, 1, 1)))
            .ThrowsException();

        await Assert.That((await ProductOf(session, 1)).Version).IsEqualTo(before.Version);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_owner_with_a_composite_key_has_its_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBay(1, "a", new HashSet<string> { "cold" });
        await session.AddBay(1, "b", new HashSet<string> { "dry" });
        await session.LogBay(1, "a", 5);
        await session.LogBay(1, "a", 7);

        var rows = await harness.RowsAsync(
            $"SELECT bay_shop || bay_code || position || ':' || value FROM {Name(provider, "bay_log")} ORDER BY position"
        );

        await Assert.That(string.Join(" ", rows)).IsEqualTo("1a0:5 1a1:7");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_and_the_collection_written_after_it_run_together(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.StockProduct(3, "stool", "oak");

        var product = await ProductOf(session, 3);

        await Assert.That(written).IsEqualTo(1);
        await Assert.That(product.Tags.SetEquals(["oak"])).IsTrue();
    }

    // The statement of an owner gives the key after its result, which is not what the binding holds (053).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_that_writes_collections_gives_its_own_result(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.CopyProduct(7, "desk", new HashSet<string> { "oak" }, 8);

        var product = provider == "postgres" ? "rack.product" : "\"rack.product\"";
        var names = await harness.RowsAsync($"SELECT name FROM {product} ORDER BY id");

        var copy = await ProductOf(session, 8);

        await Assert.That(string.Join(",", names)).IsEqualTo("desk,desk");
        await Assert.That(copy.Tags.SetEquals(["oak", "desk"])).IsTrue();
        await Assert.That(string.Join(",", copy.Steps)).IsEqualTo("desk");
    }

    // One for the owners, one for every item of all of them, and the commit.
    [Test]
    public async Task The_items_of_several_owners_take_one_round_trip_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();

        for (var id = 1; id <= 3; id++)
        {
            await session.AddProduct(id, "chair");
        }

        relay.CountTrips();

        var written = await session.RestockProducts(
            "chair",
            new HashSet<string> { "oak", "ash" },
            "cut"
        );

        await Assert.That(relay.Trips).IsEqualTo(3);
        await Assert.That(written).IsEqualTo(3);

        for (var id = 1; id <= 3; id++)
        {
            var product = await ProductOf(session, id);

            await Assert.That(product.Tags.SetEquals(["oak", "ash"])).IsTrue();
            await Assert.That(string.Join(",", product.Steps)).IsEqualTo("cut");
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_items_of_a_struct_are_written_with_all_of_their_members(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var pine = new Address("Pine", 1, null);
        var oak = new Address("Oak", 2, "900");
        var ash = new Address("Ash", 3, "100");

        await session.AddFullCustomer(
            1,
            [pine, oak],
            new Dictionary<string, Address> { ["home"] = pine, ["work"] = oak }
        );

        await session.AddAddress(1, ash);
        await session.AddAddresses(1, [pine, ash]);
        await session.SetPlace(1, "home", ash);
        await session.RemovePlace(1, "work");

        var written = await CustomerOf(session, 1);

        await Assert.That(written.Addresses).IsEquivalentTo([pine, oak, ash, pine, ash]);
        await Assert.That(written.Places.Single().Key).IsEqualTo("home");
        await Assert.That(written.Places["home"]).IsEqualTo(ash);

        // Every item that is equal goes, one whose member is NULL included; one that differs in it stays.
        await session.RemoveAddress(1, pine with { Zip = "1" });
        await session.RemoveAddress(1, pine);

        var removed = await CustomerOf(session, 1);

        await Assert.That(removed.Addresses).IsEquivalentTo([oak, ash, ash]);

        await session.RemoveAddresses(1, [ash, pine]);

        var emptied = await CustomerOf(session, 1);

        await Assert.That(emptied.Addresses).IsEquivalentTo([oak]);

        await session.SetAddresses(1, [ash, pine]);

        var replaced = await CustomerOf(session, 1);

        await Assert.That(replaced.Addresses[0]).IsEqualTo(ash);
        await Assert.That(replaced.Addresses[1]).IsEqualTo(pine);
        await Assert.That(replaced.Version).IsEqualTo(written.Version + 4);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_struct_is_sought_by_all_of_its_members(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var pine = new Address("Pine", 1, null);

        await session.AddFullCustomer(1, [pine], new Dictionary<string, Address>());

        var found = await session.CustomersAt(pine).ToListAsync();
        var other = await session.CustomersAt(pine with { Zip = "1" }).ToListAsync();
        var numbered = await session.CustomersAt(pine with { Number = 2 }).ToListAsync();

        await Assert.That(found.Single().Id).IsEqualTo(1L);
        await Assert.That(other.Count).IsEqualTo(0);
        await Assert.That(numbered.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_optional_and_json_members_of_a_struct_are_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var full = new Reading(
            WallClockDateTime.From(new DateTime(2026, 3, 4, 5, 6, 7)),
            new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            'x',
            7,
            "{\"a\": 1}",
            1.5m
        );

        var empty = new Reading(null, null, null, null, null, null);

        await session.AddMeter(1);
        await session.SetReadings(1, [full, empty]);
        await session.AddReading(1, full);

        var written = await MeterOf(session, 1);

        await Assert.That(written.Readings).IsEquivalentTo([full, empty, full]);
        await Assert.That((await session.MetersWith(full).ToListAsync()).Count).IsEqualTo(1);

        await session.RemoveReading(1, full);

        var removed = await MeterOf(session, 1);

        await Assert.That(removed.Readings).IsEquivalentTo([empty]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_of_exact_json_keeps_its_text(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var spaced = new Note("{ \"a\" :1 }", "[1,  2]");
        var bare = new Note(null, "{}");

        await session.AddMeter(1);
        await session.SetNotes(1, [spaced]);
        await session.AddNote(1, bare);

        var written = await MeterOf(session, 1);

        await Assert.That(written.Notes).IsEquivalentTo([spaced, bare]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_optional_instant_of_local_time_is_written_as_its_instant(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var local = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);

        await session.AddMeter(1);
        await session.SetReadings(1, [new Reading(null, local, null, null, null, null)]);

        var written = (await MeterOf(session, 1)).Readings.Single();

        await Assert.That(written.Seen!.Value.ToUniversalTime()).IsEqualTo(local.ToUniversalTime());
    }

    // Each member is a list of its own, and the lists are joined by the place of the item in each.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Many_items_of_a_struct_are_written_and_removed_at_once(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var wides = Enumerable
            .Range(0, 200)
            .Select(x => new Wide(x, x, x, x, x, x, x, x, x, x + 1))
            .ToList();

        await session.AddMeter(1);
        await session.SetWides(1, wides);

        var written = (await session.MeterWides(1).ToListAsync()).Single();

        await Assert.That(written.Wides).IsEquivalentTo(wides);

        await session.RemoveWides(1, [.. wides.Skip(10)]);

        var removed = (await session.MeterWides(1).ToListAsync()).Single();

        await Assert.That(removed.Wides).IsEquivalentTo(wides.Take(10));
    }

    private static async Task<MeterValuesResult> MeterOf(ISession session, int id) =>
        (await session.MeterValues(id).ToListAsync()).Single();

    private static async Task<CustomerAddressesResult> CustomerOf(ISession session, long id) =>
        (await session.CustomerAddresses(id).ToListAsync()).Single();

    private static async Task<ProductValuesResult> ProductOf(ISession session, int id) =>
        (await session.ProductValues(id).ToListAsync()).Single();

    private static string Name(string provider, string table) =>
        provider == "postgres" ? $"\"rack\".\"{table}\"" : $"\"{table}\"";

    private static string Tags(string provider) => Name(provider, "product_tags");

    private static async Task<ProviderHarness> WithFilledProduct(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddFilledProduct(
            1,
            "chair",
            new Dictionary<string, string> { ["en"] = "Chair", ["pt"] = "Cadeira" },
            new HashSet<string> { "wood", "brown" },
            ["cut", "glue", "cut"]
        );

        return harness;
    }
}
