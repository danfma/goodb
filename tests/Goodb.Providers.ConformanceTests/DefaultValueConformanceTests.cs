using Goodb.Abstractions.Migrations;
using Goodb.Providers.ConformanceTests.Schema.Defaults;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 029: what an insert leaves out is written as the schema says.</summary>
public sealed class DefaultValueConformanceTests
{
    private const string Note = "it's\n'two' \\\\ lines";

    private static readonly Guid RefId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly DateTime At = new(2024, 1, 2, 2, 4, 5, 500, DateTimeKind.Utc);

    private static readonly DateTime Local = new(2024, 1, 2, 3, 4, 5);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_left_out_has_the_value_of_the_schema(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await AssertFilled(session, await session.AddEntry("one"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_value_holds_over_a_table_without_a_default(string provider)
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);
        await harness.ExecuteAsync(TableWithoutDefaults(provider));
        await using var session = await harness.Factory.OpenSessionAsync();

        await AssertFilled(session, await session.AddEntry("one"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_column_has_the_default_for_what_another_tool_inserts(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var table = provider == "postgres" ? "defaults.entry" : "\"defaults.entry\"";
        await harness.ExecuteAsync($"INSERT INTO {table} (title) VALUES ('by hand')");
        await using var session = await harness.Factory.OpenSessionAsync();

        await AssertFilled(session, await session.Entries().SingleAsync());
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_written_value_and_a_written_null_stay(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.AddEntryWithStatus("one", "shut", "said");
        var nulled = await session.AddEntryWithoutTag("two");

        await Assert.That(written.Status).IsEqualTo("shut");
        await Assert.That(written.Tag).IsEqualTo("said");
        await Assert.That(nulled.Tag).IsNull();
        await Assert.That(nulled.Status).IsEqualTo("open");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_update_of_a_conflict_keeps_the_value_of_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var first = await session.AddEntryWithStatus("one", "shut", "kept");

        var updated = await session.Retitle(first.Id, "two");

        await Assert.That(updated.Title).IsEqualTo("two");
        await Assert.That(updated.Status).IsEqualTo("shut");
        await Assert.That(updated.Tag).IsEqualTo("kept");
        await Assert.That(updated.CreatedAt).IsEqualTo(first.CreatedAt);
    }

    [Test]
    public async Task A_required_member_is_added_to_a_table_that_has_rows()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        var id = new ColumnSnapshot("id", "Int", true, true, null);
        database.Capture(Items(id));
        await database.ApplyAsync();
        await database.QueryAsync("INSERT INTO app.item (id) VALUES (1) RETURNING ''");
        database.Capture(Items(id, new("status", "String", true, false, "'open'")));

        var added = await database.ApplyAsync();
        database.Capture(Items(id, new("status", "String", true, false, "'new'")));
        var changed = await database.ApplyAsync();
        await database.QueryAsync("INSERT INTO app.item (id) VALUES (2) RETURNING ''");

        await Assert.That(added.Refusal).IsNull();
        await Assert.That(changed.Refusal).IsNull();
        await Assert
            .That(await database.QueryAsync("SELECT status FROM app.item ORDER BY id"))
            .IsEquivalentTo(["open", "new"]);
    }

    private static SchemaSnapshot Items(params ColumnSnapshot[] columns) =>
        new(1, ["app"], [new TableSnapshot("app", "item", columns, [])]);

    private static async Task AssertFilled(
        Goodb.Abstractions.Sessions.ISession session,
        Entry entry
    )
    {
        var found = await session
            .EntriesAsFilled(
                "open",
                Note,
                'x',
                200,
                -3,
                5,
                long.MinValue,
                0.1f,
                2.5,
                1.50m,
                true,
                RefId,
                At,
                Local,
                new DateOnly(2024, 1, 2),
                new TimeOnly(13, 45)
            )
            .ToListAsync();

        await Assert.That(found.Select(x => x.Id)).Contains(entry.Id);
        await Assert
            .That(entry.Price.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("1.50");
        await Assert.That(entry.Doc).IsEqualTo("{}");
        await Assert.That(entry.Raw).IsEqualTo("[1,2]");
        await Assert.That(entry.Tag).IsEqualTo("maybe");
        await Assert.That(entry.UpdatedAt).IsEqualTo(entry.CreatedAt);
        await Assert.That(entry.CreatedAt).IsGreaterThan(DateTime.UtcNow.AddMinutes(-5));
    }

    private static string TableWithoutDefaults(string provider)
    {
        var (table, key, real, single, number, moment, document, raw) =
            provider == "postgres"
                ? (
                    "defaults.entry",
                    "bigint GENERATED ALWAYS AS IDENTITY",
                    "double precision",
                    "real",
                    "numeric",
                    "timestamptz",
                    "jsonb",
                    "json"
                )
                : ("\"defaults.entry\"", "INTEGER", "REAL", "REAL", "TEXT", "TEXT", "TEXT", "TEXT");

        var (small, whole, large) =
            provider == "postgres"
                ? ("smallint", "integer", "bigint")
                : ("INTEGER", "INTEGER", "INTEGER");

        var (uuid, local, day, hour, flag) =
            provider == "postgres"
                ? ("uuid", "timestamp", "date", "time", "boolean")
                : ("TEXT", "TEXT", "TEXT", "TEXT", "INTEGER");

        var schema = provider == "postgres" ? "CREATE SCHEMA defaults; " : string.Empty;

        return schema
            + $"CREATE TABLE {table} (id {key} PRIMARY KEY, status text NOT NULL, note text NOT NULL, "
            + $"letter text NOT NULL, tiny {small} NOT NULL, small {small} NOT NULL, qty {whole} NOT NULL, "
            + $"least {large} NOT NULL, single {single} NOT NULL, ratio {real} NOT NULL, price {number} NOT NULL, "
            + $"flag {flag} NOT NULL, ref_id {uuid} NOT NULL, at {moment} NOT NULL, local {local} NOT NULL, "
            + $"day {day} NOT NULL, hour {hour} NOT NULL, doc {document} NOT NULL, raw {raw} NOT NULL, "
            + $"created_at {moment} NOT NULL, updated_at {moment} NOT NULL, tag text, title text NOT NULL)";
    }
}
