using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A collection of values (037) is searched in the database: <c>Contains</c> and <c>in</c>, <c>ContainsKey</c> and
/// <c>Count</c> answer as the .NET collections do, on both databases.
/// </summary>
public sealed class ValueCollectionSearchConformanceTests
{
    private static readonly DateTime Instant = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static readonly DateTime Clock = new(1999, 9, 9, 9, 9, 9);

    private static readonly Guid Id = new("6f9619ff-8b86-d011-b42d-00c04fc964ff");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Contains_and_in_are_one(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await Ids(session.CratesTagged("b"))).IsEqualTo("2 3");
        await Assert.That(await Ids(session.CratesIn("b"))).IsEqualTo("2 3");
        await Assert.That(await Ids(session.CratesLet("b"))).IsEqualTo("2 3");
        await Assert.That(await Ids(session.CratesTagged("B"))).IsEqualTo("");
        await Assert.That(await Ids(session.CratesNotTagged("b"))).IsEqualTo("1");
        await Assert.That(await Ids(session.CratesPinned())).IsEqualTo("3");
        await Assert.That(await Ids(session.CratesMarked(5))).IsEqualTo("3");
        await Assert.That((await session.NotesTagged("b").ToListAsync()).Single().Id).IsEqualTo(2);

        var shelf = (await session.CratesOfShelfTagged(1, "b").ToListAsync()).Single();

        await Assert.That(string.Join(' ', shelf.Crates.Select(x => x.Id))).IsEqualTo("2 3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_of_every_kind_are_found_by_value(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var day = new DateOnly(2024, 2, 29);
        var time = new TimeOnly(12, 30, 0);
        var later = time.Add(TimeSpan.FromMicroseconds(5));

        await Assert.That(await Ids(session.CratesAmount(1.5m))).IsEqualTo("3");
        await Assert.That(await Ids(session.CratesAmount(2m))).IsEqualTo("");
        await Assert
            .That(await Ids(session.CratesAt(Instant, Clock, day, time, Id)))
            .IsEqualTo("3");
        await Assert
            .That(await Ids(session.CratesAt(Instant, Clock, day, later, Id)))
            .IsEqualTo("");
        await Assert.That(await Ids(session.CratesFlagged())).IsEqualTo("3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_map_is_searched_by_its_keys(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await Ids(session.CratesKeyed("en"))).IsEqualTo("3");
        await Assert.That(await Ids(session.CratesKeyed("fr"))).IsEqualTo("");
        await Assert.That(await Ids(session.CratesPriced(-4))).IsEqualTo("3");
        await Assert.That(await Ids(session.CratesPriced(4))).IsEqualTo("");
        await Assert.That(await Ids(session.CratesLogged(Instant))).IsEqualTo("3");
        await Assert.That(await Ids(session.CratesLogged(Instant.AddSeconds(1)))).IsEqualTo("");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Count_counts_items_and_entries(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var sizes = await session.CrateSizes().ToListAsync();

        await Assert
            .That(string.Join(' ', sizes.Select(x => $"{x.Tags},{x.Images},{x.Titles},{x.Tagged}")))
            .IsEqualTo("0,0,0,False 1,2,0,True 2,0,1,True");
        await Assert.That(await Ids(session.CratesWithMany(1))).IsEqualTo("2 3");
        await Assert.That(await Ids(session.CratesWithMany(3))).IsEqualTo("3");

        // A note refers to the crate that the delete finds.
        await harness.ExecuteAsync(
            provider == "postgres" ? "DELETE FROM stash.note" : "DELETE FROM \"stash.note\""
        );
        await Assert.That(await session.DropTagged("pinned")).IsEqualTo(1);
    }

    // The operators that the statements use are those a GIN index of the column serves.
    [Test]
    public async Task Postgres_serves_a_search_from_a_gin_index()
    {
        // Over updated rows, a new index is not read while an older transaction of the server runs, so the table is empty.
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync("CREATE INDEX crate_tags ON stash.crate USING gin (tags)");
        await harness.ExecuteAsync("CREATE INDEX crate_titles ON stash.crate USING gin (titles)");

        await using var connection = new Npgsql.NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();

        await using (
            var off = new Npgsql.NpgsqlCommand(
                // A GIN index is only read through a bitmap. Without the other two, the planner of a table of three rows
                // cannot prefer to walk the primary key and filter.
                "SET enable_seqscan = off; SET enable_indexscan = off; SET enable_indexonlyscan = off",
                connection
            )
        )
        {
            await off.ExecuteNonQueryAsync();
        }

        await Assert
            .That(await Plan(connection, "(tags @> ARRAY[CAST('b' AS text)])"))
            .Contains("crate_tags");
        await Assert
            .That(await Plan(connection, "(titles ? CAST('en' AS text))"))
            .Contains("crate_titles");
    }

    private static async Task<string> Plan(Npgsql.NpgsqlConnection connection, string condition)
    {
        await using var command = new Npgsql.NpgsqlCommand(
            $"EXPLAIN SELECT id FROM stash.crate WHERE {condition}",
            connection
        );

        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    private static async Task<string> Ids(IAsyncEnumerable<Crate> rows) =>
        string.Join(' ', (await rows.ToListAsync()).Select(x => x.Id));

    private static async Task<ProviderHarness> Seeded(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);
        await session.AddCrate(2, 1);
        await session.TagCrate(2, "b");
        await session.AddImages(2, ["x", "x"]);
        await session.AddFullCrate(
            3,
            1,
            new HashSet<string> { "b", "pinned" },
            [],
            [5, 5],
            new Dictionary<string, string> { ["en"] = "Crate" },
            [true],
            new HashSet<char>(),
            [7],
            [],
            new HashSet<long>(),
            [1.500m],
            new HashSet<Guid> { Id },
            [Instant],
            new HashSet<DateTime> { Clock },
            [new DateOnly(2024, 2, 29)],
            [new TimeOnly(12, 30, 0)],
            new Dictionary<int, decimal> { [-4] = 1m },
            new Dictionary<DateTime, DateTime> { [Instant] = Clock }
        );
        await harness.ExecuteAsync(
            provider == "postgres"
                ? "INSERT INTO stash.note (id, crate_id) VALUES (1, NULL), (2, 3)"
                : "INSERT INTO \"stash.note\" (id, crate_id) VALUES (1, NULL), (2, 3)"
        );

        return harness;
    }
}
