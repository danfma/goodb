using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.TablePairs;
using Goodb.UserTypes.Domain;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A collection with a table of its own (048) beside column types, types of the user, optional shapes, items
/// of maps and bytes, on both databases.</summary>
public sealed class CollectionTablePairConformanceTests
{
    private static readonly Guid Key = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly DateTime Noon = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_another_column_type_holds_its_collections(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBadge(Key, new HashSet<string> { "a" }, [StopAt(Noon, "a@b.co")]);
        await session.TagBadge(Key, "b", StopAt(Noon.AddHours(1), "c@d.co"));

        var badge = await BadgeAsync(session);

        await Assert.That(badge.Tags.Order()).IsEquivalentTo(["a", "b"]);
        await Assert.That(badge.Stops.Count).IsEqualTo(2);

        await session.UntagBadge(Key, "a", badge.Stops[0]);
        var left = await BadgeAsync(session);

        await Assert.That(left.Tags).IsEquivalentTo(["b"]);
        await Assert.That(left.Stops.Single().Mail).IsEqualTo(Email.From("c@d.co"));

        await session.ReplaceBadge(Key, new HashSet<string> { "z" }, []);
        var replaced = await BadgeAsync(session);

        await Assert.That(replaced.Tags).IsEquivalentTo(["z"]);
        await Assert.That(replaced.Stops).IsEmpty();
        await Assert.That(await session.DropBadge(Key)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_members_of_an_item_are_written_read_and_searched_as_their_types(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var full = StopAt(Noon, "a@b.co") with
        {
            Backup = Email.From("b@b.co"),
            Again = Visit.From(Noon.AddDays(1)),
            Seal = [9, 0, 255],
            Note = "as is",
        };

        await session.AddBadge(
            Key,
            new HashSet<string>(),
            [full, StopAt(Noon.AddHours(1), "c@d.co")]
        );

        var read = (await BadgeAsync(session)).Stops;

        await Assert.That(read[0].Mail).IsEqualTo(full.Mail);
        await Assert.That(read[0].Backup).IsEqualTo(full.Backup);
        await Assert.That(read[0].At).IsEqualTo(full.At);
        await Assert.That(read[0].Again).IsEqualTo(full.Again);
        await Assert.That(read[0].Stamp).IsEquivalentTo(full.Stamp);
        await Assert.That(read[0].Seal!).IsEquivalentTo(full.Seal);
        await Assert.That(read[0].Code).IsEqualTo(full.Code);
        await Assert.That(read[0].Note).IsEqualTo(full.Note);
        await Assert.That(read[1].Backup).IsNull();
        await Assert.That(read[1].Again).IsNull();
        await Assert.That(read[1].Seal).IsNull();

        await Assert.That(await session.BadgesWith(full).CountAsync()).IsEqualTo(1);
        await Assert
            .That(await session.BadgesWith(full with { Seal = [9] }).CountAsync())
            .IsEqualTo(0);
        await Assert.That(await session.BadgesStamped(full.Stamp).CountAsync()).IsEqualTo(1);
        await Assert.That(await session.BadgesStamped([7]).CountAsync()).IsEqualTo(0);

        await session.UntagBadge(Key, "none", full);

        await Assert
            .That((await BadgeAsync(session)).Stops.Single().Mail.Value)
            .IsEqualTo("c@d.co");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_instant_of_a_type_of_the_user_that_is_not_UTC_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var local = StopAt(DateTime.SpecifyKind(Noon, DateTimeKind.Unspecified), "a@b.co");

        await Assert
            .That(async () => await session.AddBadge(Key, new HashSet<string>(), [local]))
            .Throws<ArgumentException>();

        await Assert
            .That(async () =>
                await session.AddBadge(
                    Key,
                    new HashSet<string>(),
                    [StopAt(Noon, "a@b.co") with { Again = local.At }]
                )
            )
            .Throws<ArgumentException>();

        await Assert.That(await session.Badge(Key).ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_a_type_of_the_user_holds_its_collections(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var id = MemberId.From(Key);
        var first = StopAt(Noon, "a@b.co");

        await session.AddCaller(
            id,
            new HashSet<string> { "home" },
            new Dictionary<string, Stop> { ["home"] = first }
        );

        await session.SetStop(id, "work", StopAt(Noon.AddHours(2), "w@b.co"));
        await session.SetStop(id, "home", first with { Note = "moved" });

        var at = await session.CallersAt(first.At, first.Mail).ToListAsync();
        var caller = (await session.Caller(id).ToListAsync()).Single();

        await Assert.That(at.Single().Id).IsEqualTo(id);
        await Assert.That(at.Single().Mails).IsEqualTo(2);
        await Assert.That(caller.Tags.Order()).IsEquivalentTo(["home", "work"]);
        await Assert.That(caller.Stops["home"].Note).IsEqualTo("moved");
        await Assert.That(caller.Stops["work"].Mail.Value).IsEqualTo("w@b.co");

        await session.RemoveStop(id, "home");
        var left = (await session.Caller(id).ToListAsync()).Single();

        await Assert.That(left.Stops.Keys).IsEquivalentTo(["work"]);
        await Assert.That(left.Tags).IsEquivalentTo(["work"]);
    }

    // 047: the shape of a reference that may be absent, with the collections of its target.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_of_an_optional_reference_holds_its_collections(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBadge(Key, new HashSet<string> { "a" }, [StopAt(Noon, "a@b.co")]);
        await session.AddVisitor(1, Key);
        await session.AddVisitorAlone(2);

        var visitors = await session.Visitors().ToListAsync();

        await Assert.That(visitors[0].Badge!.Tags).IsEquivalentTo(["a"]);
        await Assert.That(visitors[0].Badge!.Stops.Single().Mail.Value).IsEqualTo("a@b.co");
        await Assert.That(visitors[1].Badge).IsNull();
    }

    // 047: one item of a map of entities that have collections of their own.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_of_entities_with_collections_is_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddCabinet(1);
        await session.AddCabinet(2);
        await session.AddDrawer(10, 1, "top", new HashSet<string> { "pen" });

        var drawers = await session.DrawerOf("top").ToListAsync();

        await Assert.That(drawers[0].Drawer!.Id).IsEqualTo(10);
        await Assert.That(drawers[1].Drawer).IsNull();
    }

    // 050: every statement of a write of collections goes to the log, and no value of an item with it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_statements_of_a_collection_are_logged_without_their_values(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var log = new RecordedLog();

        await using var factory = new SessionFactory(
            provider == "postgres"
                ? GoodbPostgres.CreateDataSource(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateDataSource(harness.ConnectionString, log.ForSqlite())
        );

        await using var session = await factory.OpenSessionAsync();

        await session.AddBadge(Key, new HashSet<string> { "private-tag" }, []);
        await session.TagBadge(Key, "private-second", StopAt(Noon, "private@b.co"));

        var written = log
            .Entries.Where(x => x.Properties.ContainsKey("Sql"))
            .Select(x => x.Sql)
            .ToList();

        await Assert.That(written.Count(x => x.Contains("badge_tags"))).IsEqualTo(2);
        await Assert.That(written.Count(x => x.Contains("badge_stops"))).IsEqualTo(2);
        await Assert.That(log.Entries.Any(x => x.Message.Contains("private"))).IsFalse();
    }

    // What the session's transaction undoes takes the items with their owner.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_of_collections_is_part_of_the_transaction_of_its_session(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (await session.BeginTransactionAsync())
        {
            await session.AddBadge(Key, new HashSet<string> { "a" }, [StopAt(Noon, "a@b.co")]);
        }

        await Assert.That(await session.Badge(Key).ToListAsync()).IsEmpty();
    }

    private static Stop StopAt(DateTime at, string mail) =>
        new(Email.From(mail), null, Visit.From(at), null, [1, 2, 3], null, Key, null);

    private static async Task<BadgeResult> BadgeAsync(ISession session) =>
        (await session.Badge(Key).ToListAsync()).Single();
}
