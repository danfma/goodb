using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Items;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>047: one item of a map, and collections of values read from an entity, on both databases.</summary>
public sealed class MapItemConformanceTests
{
    private static readonly string[] Named = ["1 Chair ", "2 Table deux"];

    private static readonly Guid Code = new("9b0c4a52-2f0e-4c5b-8d0a-5d3e0b7a1c11");

    private static readonly DateOnly Day = new(2026, 3, 4);

    private static readonly DateTime Instant = new(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_of_values_is_its_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var row = (await session.ItemValues(1, "a", Day, Code, 2).ToListAsync()).Single();

        await Assert.That(row.Label).IsEqualTo("one");
        await Assert.That(row.Spoken).IsEqualTo("oui");
        await Assert.That(row.Weight).IsEqualTo(2.50m);
        await Assert.That(row.Constant).IsEqualTo(1.25m);
        await Assert.That(row.Flag).IsTrue();
        await Assert.That(row.OwnFlag).IsTrue();
        await Assert.That(row.Seen).IsEqualTo(Instant);
        await Assert.That(row.OwnSeen).IsEqualTo(Instant);
        await Assert.That(row.Missing).IsNull();
        await Assert.That(row.Fallback).IsEqualTo("none");
        await Assert.That(row.Length).IsEqualTo(3);

        var empty = (await session.ItemValues(3, "a", Day, Code, 2).ToListAsync()).Single();

        await Assert.That(empty.Label).IsNull();
        await Assert.That(empty.Flag).IsNull();
        await Assert.That(empty.Weight).IsNull();
        await Assert.That(empty.Seen).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_of_entities_is_the_entity(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var row = (await session.ItemEntity(1, "fr").ToListAsync()).Single();

        await Assert.That(row.Text).IsEqualTo("Chaise");
        await Assert.That(row.Upper).IsEqualTo("CHAISE");
        await Assert.That(row.Owner).IsEqualTo(1);
        await Assert.That(row.Note).IsNull();
        await Assert.That(row.Whole!.Id).IsEqualTo(12);
        await Assert.That(row.Whole.Text).IsEqualTo("Chaise");
        await Assert.That(row.Whole.Locale).IsEqualTo("fr");
        await Assert.That(row.Whole.Ware.Id).IsEqualTo(1);
        await Assert.That(row.Whole.Note).IsNull();
        await Assert.That(row.Shaped!.Locale).IsEqualTo("fr");
        await Assert.That(row.Shaped.Text).IsEqualTo("Chaise");
        await Assert.That(row.Typed).IsEqualTo(new TitleCard(12, "Chaise"));
        await Assert.That(row.Name).IsEqualTo("Chaise");

        var none = (await session.ItemEntity(1, "de").ToListAsync()).Single();

        await Assert.That(none.Text).IsNull();
        await Assert.That(none.Upper).IsNull();
        await Assert.That(none.Owner).IsNull();
        await Assert.That(none.Whole).IsNull();
        await Assert.That(none.Shaped).IsNull();
        await Assert.That(none.Typed).IsNull();
        await Assert.That(none.Name).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_and_a_let_hold_an_item(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var shaped = (await session.ItemShaped(1, "en").ToListAsync()).Single();

        await Assert.That(shaped.Heading!.Text).IsEqualTo("Chair");
        await Assert.That(shaped.Label).IsNull();

        var named = await session.ItemLet("en").ToListAsync();

        await Assert.That(named.Select(x => $"{x.Id} {x.Text} {x.Label}")).IsEquivalentTo(Named);
        await Assert.That(named[0].Title!.Locale).IsEqualTo("en");
        await Assert.That(named[0].Whole!.Text).IsEqualTo("Chair");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_keys_of_one_map_are_two_items(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var french = await session.ItemEntity(1, "fr").ToListAsync();

        await Assert.That(french.Single().Name).IsEqualTo("Chaise");
        await Assert.That(french.Single().English).IsEqualTo("Chair");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Queries_side_by_side_read_each_the_items_of_their_own_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);
        await session.AddMakerTitle(1, 1, "en", "Workshop");

        var row = (
            await session.ItemsOfTwoOwners("en", "Chair", "Workshop").ToListAsync()
        ).Single();

        await Assert.That(row.Ware).IsTrue();
        await Assert.That(row.Maker).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_and_an_order_read_an_item(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        await Assert.That(await Ids(session.WaresTitled("en", "Table"))).IsEqualTo("2");
        await Assert.That(await Ids(session.WaresUntitled("fr", "one"))).IsEqualTo("1,2,3");
        await Assert.That(await Ids(session.WaresUntitled("en", "one"))).IsEqualTo("1,3");
        await Assert.That(await Ids(session.WaresNotLabelled("en", "one"))).IsEqualTo("2");

        var ordered = await session.WaresByTitle("en").ToListAsync();

        await Assert
            .That(string.Join(',', ordered.Select(x => $"{x.Id}:{x.Heading?.Text}")))
            .IsEqualTo("2:Table,1:Chair,3:");

        await Assert.That(await Ids(session.WaresMaybe("Table", null))).IsEqualTo("1,2,3");

        await Assert.That(await Ids(session.WaresMaybe("Table", "en"))).IsEqualTo("2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Writing_one_item_reads_as_it_was_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        await Assert.That(await session.Relabel(1, "b", "two")).IsEqualTo(1);
        await Assert.That(await session.RelabelRead(1, "b", "c")).IsEqualTo(1);
        await Assert.That(await session.RelabelRead(1, "nothing", "d")).IsEqualTo(0);

        var row = (await session.ItemValues(1, "c", Day, Code, 2).ToListAsync()).Single();

        await Assert.That(row.Label).IsEqualTo("copied");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_holds_the_values_of_an_entity(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var ware = (await session.WareCollections(1).ToListAsync()).Single();

        await Assert
            .That(ware.Names.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"))
            .IsEquivalentTo(["en=Chair", "es=Chair", "fr=Chaise"]);
        await Assert.That(ware.Texts.Order()).IsEquivalentTo(["Chair", "Chaise"]);

        await Assert.That(ware.Texts.Contains("Chaise")).IsTrue();
        await Assert.That(ware.EveryText.Order()).IsEquivalentTo(["Chair", "Chair", "Chaise"]);
        await Assert.That(string.Join(',', ware.Ordered)).IsEqualTo("Chaise,Chair,Chair");
        await Assert.That(ware.Maker!.Emails.Order()).IsEquivalentTo(["a@x", "b@x"]);

        var empty = (await session.WareCollections(3).ToListAsync()).Single();

        await Assert.That(empty.Names.Count).IsEqualTo(0);
        await Assert.That(empty.Texts.Count).IsEqualTo(0);
        await Assert.That(empty.EveryText.Count).IsEqualTo(0);
        await Assert.That(empty.Ordered.Count).IsEqualTo(0);
        await Assert.That(empty.Maker).IsNull();

        var composed = (await session.WareComposed(1).ToListAsync()).Single();

        await Assert.That(composed.Names.Count).IsEqualTo(3);
        await Assert.That(composed.Texts.Order()).IsEquivalentTo(["Chair", "Chaise"]);
        await Assert.That(composed.Emails.Order()).IsEquivalentTo(["a@x", "b@x"]);

        var bare = (await session.WareComposed(3).ToListAsync()).Single();

        await Assert.That(bare.Emails.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_methods_of_a_collection_ask_the_database(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var asked = (await session.WareAsked(1, "Chair", "fr", "b@x").ToListAsync()).Single();

        await Assert.That(asked.Any).IsTrue();
        await Assert.That(asked.AnyOf).IsTrue();
        await Assert.That(asked.All).IsFalse();
        await Assert.That(asked.Count).IsEqualTo(2);
        await Assert.That(asked.Others).IsEqualTo(1);
        await Assert.That(asked.Every).IsEqualTo(3);
        await Assert.That(asked.Last).IsEqualTo("Chaise");
        await Assert.That(asked.Longest).IsEqualTo(6);
        await Assert.That(asked.Letters).IsEqualTo(11);
        await Assert.That(asked.EveryLetter).IsEqualTo(16);
        await Assert.That(asked.Has).IsTrue();
        await Assert.That(asked.HasIn).IsTrue();
        await Assert.That(asked.HasKey).IsTrue();
        await Assert.That(asked.Name).IsEqualTo("Chaise");
        await Assert.That(asked.Mail).IsTrue();

        var none = (await session.WareAsked(3, "Chair", "fr", "b@x").ToListAsync()).Single();

        await Assert.That(none.Any).IsFalse();
        await Assert.That(none.All).IsTrue();
        await Assert.That(none.Count).IsEqualTo(0);
        await Assert.That(none.Longest).IsNull();
        await Assert.That(none.Letters).IsEqualTo(0);
        await Assert.That(none.Has).IsFalse();
        await Assert.That(none.HasKey).IsFalse();
        await Assert.That(none.Name).IsNull();
        await Assert.That(none.Mail).IsFalse();

        await Assert.That(await Ids(session.WaresWriting("Chair"))).IsEqualTo("1");

        var all = await Ids(session.WaresNamed(null));
        await Assert.That(all).Contains("1").And.Contains("3");

        await Assert
            .That(await Ids(session.WaresNamed("fr")))
            .Contains("1")
            .And.DoesNotContain("3");

        await Assert.That(await Ids(session.WaresNamed(null, "fr"))).IsEqualTo("1");
        await Assert.That(await Ids(session.WaresNamed("none"))).IsEqualTo("");
        await Assert.That(await Ids(session.MakersOf("a@x"))).IsEqualTo("1,2");
    }

    [Test]
    public async Task A_map_whose_key_repeats_fails_in_the_read()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        await harness.ExecuteAsync(
            "ALTER TABLE items.ware_title DROP CONSTRAINT ware_title_ware_id_locale_key"
        );

        await session.AddWareTitle(99, 1, "en", "Seat");

        await Assert
            .That(async () => await session.WareCollections(1).ToListAsync())
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task An_item_of_a_map_of_entities_is_found_by_the_index_of_its_key()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();

        await harness.ExecuteAsync(
            "ALTER DATABASE "
                + new Npgsql.NpgsqlConnectionStringBuilder(harness.ConnectionString).Database
                + " SET enable_seqscan = off"
        );

        Npgsql.NpgsqlConnection.ClearAllPools();
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        await session.ItemShaped(1, "en").ToListAsync();

        const string scan = "ware_title_ware_id_locale_key on ware_title";
        var log = await harness.ServerLogWithAsync(scan);

        await Assert.That(log).Contains(scan);
    }

    private static async Task<string> Ids<T>(IAsyncEnumerable<T> rows)
        where T : notnull =>
        string.Join(
            ',',
            (await rows.ToListAsync()).Select(x => x.ToString()!.Split('=')[1].Trim(' ', '}'))
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_that_is_not_there_is_null_inside_a_collection(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var wares = (await session.ItemsInACollection("fr").ToListAsync()).Single().Wares;

        await Assert.That(wares.Select(x => x.Id)).IsEquivalentTo([1, 2, 3]);
        await Assert.That(wares[0].Whole!.Text).IsEqualTo("Chaise");
        await Assert.That(wares[0].Whole!.Ware.Id).IsEqualTo(1);
        await Assert.That(wares[0].Shaped!.Id).IsEqualTo(12);

        // The record of the shape and not the entity, which has these members too.
        await Assert
            .That(wares[0].Shaped!.GetType().Name)
            .IsEqualTo("ItemsInACollectionResultWaresShaped");

        await Assert.That(wares[2].Whole).IsNull();
        await Assert.That(wares[2].Shaped).IsNull();
    }

    [Test]
    public async Task SQLite_reads_a_map_value_with_the_character_zero_whole()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.AddWare(
            1,
            "en",
            Day,
            Code,
            new Dictionary<string, string> { ["k"] = "a\0b", ["k\0x"] = "c\0d" },
            new Dictionary<int, decimal>(),
            new Dictionary<Guid, bool>(),
            new Dictionary<DateOnly, DateTime>()
        );

        await Assert.That(inserted.Labels["k"]).IsEqualTo("a\0b");
        await Assert.That(inserted.Labels["k\0x"]).IsEqualTo("c\0d");

        var byKey = (await session.ItemValues(1, "k", Day, Code, 1).ToListAsync()).Single();
        var byNulKey = (await session.ItemValues(1, "k\0x", Day, Code, 1).ToListAsync()).Single();

        await Assert.That(byKey.Label).IsEqualTo("a\0b");
        await Assert.That(byNulKey.Label).IsEqualTo("c\0d");

        await Assert.That(await session.Relabel(1, "updated", "x\0y")).IsEqualTo(1);

        var updated = (await session.ItemValues(1, "updated", Day, Code, 1).ToListAsync()).Single();

        await Assert.That(updated.Label).IsEqualTo("x\0y");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_empty_text_value_in_a_map_is_read_as_empty_text(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddWare(
            1,
            "en",
            Day,
            Code,
            new Dictionary<string, string> { ["blank"] = string.Empty },
            new Dictionary<int, decimal>(),
            new Dictionary<Guid, bool>(),
            new Dictionary<DateOnly, DateTime>()
        );

        var row = (await session.ItemValues(1, "blank", Day, Code, 1).ToListAsync()).Single();

        await Assert.That(row.Label).IsEqualTo(string.Empty);
    }

    internal static async Task Fill(ISession session)
    {
        await session.AddMaker(1);
        await session.AddContact(1, 1, "a@x");
        await session.AddContact(2, 1, "b@x");

        await session.AddWare(
            1,
            "fr",
            Day,
            Code,
            new Dictionary<string, string> { ["a"] = "one", ["fr"] = "oui" },
            new Dictionary<int, decimal> { [1] = 1.25m, [2] = 2.50m },
            new Dictionary<Guid, bool> { [Code] = true },
            new Dictionary<DateOnly, DateTime> { [Day] = Instant }
        );

        await session.AddWare(
            2,
            "en",
            Day,
            Code,
            new Dictionary<string, string> { ["en"] = "deux" },
            new Dictionary<int, decimal>(),
            new Dictionary<Guid, bool>(),
            new Dictionary<DateOnly, DateTime>()
        );

        await session.AddWare(
            3,
            "de",
            Day,
            Code,
            new Dictionary<string, string>(),
            new Dictionary<int, decimal>(),
            new Dictionary<Guid, bool>(),
            new Dictionary<DateOnly, DateTime>()
        );

        await session.GiveMaker(1, 1);
        await session.GiveMaker(2, 1);
        await session.AddWareTitle(11, 1, "en", "Chair");
        await session.AddWareTitle(12, 1, "fr", "Chaise");
        await session.AddWareTitle(13, 1, "es", "Chair");
        await session.AddWareTitle(21, 2, "en", "Table");
    }
}
