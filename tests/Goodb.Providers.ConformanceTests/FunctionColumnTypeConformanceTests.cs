using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.Migrations.Status;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Periods;
using Microsoft.Data.Sqlite;

namespace Goodb.Providers.ConformanceTests;

// Feature 062: functions of the database that take and give a column type of PostgreSQL.
public sealed class FunctionColumnTypeConformanceTests
{
    private const string Closed = "[2024-01-01,2024-02-01)";

    private const string Open = "[2024-03-01,)";

    private const string Migration = "create module app; create entity T { id: Int @primary; }";

    private static readonly PeriodsSessionValues Values = new() { Window = Open };

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();

        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    // Named apart, since the analyzer refuses a constant array as an argument.
    private static int[] Ids(params int[] ids) => ids;

    private static async Task SeedAsync(ISession session)
    {
        await session.AddStay(1, Closed, Open);
        await session.AddStay(2, Open, Closed);
    }

    [Test]
    public async Task Functions_of_ranges_take_columns_parameters_session_values_and_literals()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync(Values);
        await SeedAsync(session);

        var open = await ListAsync(session.OpenStays());
        var byNote = await ListAsync(session.StaysOpenByNote());
        var given = (await ListAsync(session.IsOpenPeriod(Closed))).Single();

        await Assert.That(open.Select(x => x.Id)).IsEquivalentTo(Ids(2));
        await Assert.That(byNote.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(given.Parameter).IsFalse();
        await Assert.That(given.SessionValue).IsTrue();
        await Assert.That(given.Literal).IsTrue();
    }

    [Test]
    public async Task A_result_with_a_column_type_is_read_as_text_and_stays_of_its_type()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync(Values);
        await SeedAsync(session);

        var hulls = await ListAsync(session.StayHulls("[2024-02-01,2024-02-10)"));
        var covering = await ListAsync(session.StaysThatCover("[2024-01-05,2024-01-06)"));

        await Assert.That(hulls[0].Hull).IsEqualTo("[2024-01-01,2024-02-10)");
        await Assert.That(hulls[0].Wide).IsEqualTo("[2024-01-01,2024-02-10)");
        await Assert.That(hulls[0].Open).IsFalse();
        await Assert.That(hulls[0].First).IsEqualTo(new DateOnly(2024, 1, 1));
        await Assert.That(hulls[1].Open).IsTrue();
        await Assert.That(covering.Select(x => x.Id)).IsEquivalentTo(Ids(1));
    }

    [Test]
    public async Task A_result_goes_to_a_column_of_its_type_and_to_a_column_of_text()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync(Values);
        await SeedAsync(session);

        await session.WidenStay(1, "[2024-02-01,2024-02-10)");

        var rows = await harness.RowsAsync(
            "SELECT period::text, note FROM periods.stay WHERE id = 1"
        );

        await Assert.That(rows.Single()).Contains("[2024-01-01,2024-02-10)");
    }

    [Test]
    public async Task The_type_is_kept_through_joins_lists_texts_and_inserts()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync(Values);
        await SeedAsync(session);

        await session.AddHullStay(3, "[2024-05-01,2024-05-02)", "[2024-05-04,2024-05-05)");

        var joined = await ListAsync(session.OpenJoinedStays());

        var listed = await ListAsync(
            session.StaysWithHull("[2024-02-01,2024-02-10)", ["[2024-01-01,2024-02-10)"])
        );

        var rows = await harness.RowsAsync("SELECT note FROM periods.stay WHERE id = 3");

        await Assert.That(joined.Select(x => x.Id)).IsEquivalentTo(Ids(2));
        await Assert.That(listed.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(rows.Single()).Contains("[2024-05-01,2024-05-05)");
    }

    [Test]
    public async Task A_Uuid_that_a_function_takes_as_text_is_cast_to_it()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync(Values);

        var length = (await ListAsync(session.UuidLength(Guid.NewGuid()))).Single();

        await Assert.That(length.Length).IsEqualTo(36);
    }

    // SQLite has no such type: the values go to the function as they are stored.
    [Test]
    public async Task SQLite_passes_the_texts_as_they_are()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            new SqliteOptions { ConfigureConnection = Register }
        );

        await using var session = await factory.OpenSessionAsync(Values);
        await SeedAsync(session);

        var open = await ListAsync(session.OpenStays());
        var given = (await ListAsync(session.IsOpenPeriod(Closed))).Single();

        await Assert.That(open.Select(x => x.Id)).IsEquivalentTo(Ids(2));
        await Assert.That(given.SessionValue).IsTrue();
    }

    // 'migration status --check' and 'apply --project' ask with the types that the parameters are cast to.
    [Test]
    public async Task The_functions_are_looked_for_with_the_column_types_of_their_parameters()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var project = new SchemaSource[]
        {
            new(
                "schema/app.goql",
                "module app;\n"
                    + "function open_ended(period: String @postgres::column_type(\"daterange\")): Bool = \"pg_catalog.upper_inf\";\n"
                    + "function wrong(period: String @postgres::column_type(\"int4range\"), other: String): Bool = \"pg_catalog.upper_inf\";",
                "snake_case"
            ),
        };

        var missing = await new MigrationStatusReader(
            ReadableDirectory.From(LanguageMigrations.Files([Migration])).Directory!,
            PostgreSqlMigrationDatabase.Instance
        ).MissingFunctionsAsync(database.Superuser, project);

        await Assert.That(missing!.Count).IsEqualTo(1);
        await Assert.That(missing[0]).StartsWith("pg_catalog.upper_inf(int4range, text)");
    }

    private static void Register(SqliteConnection connection)
    {
        connection.CreateFunction(
            "goodb_open_ended",
            (string value) => value.EndsWith(",)", StringComparison.Ordinal)
        );

        connection.CreateFunction("goodb_first_day", (string value) => value.Substring(1, 10));
        connection.CreateFunction("goodb_hull", (string one, string other) => one);
    }
}
