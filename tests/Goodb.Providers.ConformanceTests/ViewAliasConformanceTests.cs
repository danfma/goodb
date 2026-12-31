using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A view of a hand that differs from the declared one in its aliases alone is that view (099, #337).</summary>
public sealed class ViewAliasConformanceTests
{
    private const string Tables = """
        create module app
        create entity Seat { id: Int @primary; room: String; place: Int @column("seat"); next: Int }
        create view Taken { from s in Seat where s.place > 0 select { s.id; s.room; s.place } }
        """;

    private const string OfOne = """from s in Seat where s.room != "A" select { s.id; s.room }""";

    private const string OfCount =
        "from s in Seat group s by s.room into g select { g.room; seats = count(g) as Long }";

    private const string OfPair =
        "from a in Seat join b in Seat on a.next == b.id where a.place > b.place select { a.id; other = b.id }";

    private const string OfNested =
        "from s in Seat select { s.id; n = count(from t in Seat where t.next == s.id) as Long }";

    private const string OfColumn = "from s in Seat select { s.id; s.place }";

    private const string OfView = "from t in Taken where t.place > 1 select { t.id; t.room }";

    [Test]
    [Arguments(OfOne, "SELECT s.id, s.room FROM app.seat s WHERE s.room <> 'A'")]
    [Arguments(OfOne, "SELECT x.id, x.room FROM app.seat x WHERE x.room <> 'A'")]
    [Arguments(OfOne, "SELECT id, room FROM app.seat WHERE room <> 'A'")]
    [Arguments(
        OfOne,
        "SELECT \"a b\\{(\"\"é\".id, \"a b\\{(\"\"é\".room FROM app.seat \"a b\\{(\"\"é\" WHERE \"a b\\{(\"\"é\".room <> 'A'"
    )]
    [Arguments(OfOne, "SELECT \":alias\".id, room FROM app.seat \":alias\" WHERE room <> 'A'")]
    [Arguments(OfOne, "SELECT room.id, room.room FROM app.seat room WHERE room.room <> 'A'")]
    [Arguments(OfCount, "SELECT room, count(*) AS seats FROM app.seat GROUP BY room")]
    [Arguments(
        OfPair,
        "SELECT b.id, a.id AS other FROM app.seat b JOIN app.seat a ON b.next = a.id WHERE b.seat > a.seat"
    )]
    [Arguments(
        OfNested,
        "SELECT id, (SELECT count(*) FROM app.seat i WHERE i.next = seat.id) AS n FROM app.seat"
    )]
    [Arguments(OfColumn, "SELECT id, seat.seat AS place FROM app.seat")]
    [Arguments(OfView, "SELECT id, room FROM app.taken WHERE place > 1")]
    public async Task Another_alias_is_the_same_view(string declared, string written)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await MakesAsync(database, written);

        await Assert.That(await RefusalAsync(database.DataSource, declared)).IsNull();
        await Assert.That(await BaselineNotesAsync(database, declared)).IsEmpty();
        await Assert.That(await StatusWarningsAsync(database, declared)).IsEmpty();
    }

    [Test]
    // The two tables of a self join are told apart by their place, whatever they are called.
    [Arguments(
        OfPair,
        "SELECT a.id, b.id AS other FROM app.seat a JOIN app.seat b ON b.next = a.id WHERE a.seat > b.seat"
    )]
    [Arguments(
        OfPair,
        "SELECT b.id, a.id AS other FROM app.seat a JOIN app.seat b ON a.next = b.id WHERE a.seat > b.seat"
    )]
    // The inner 's' hides the outer one, so the condition is of one row.
    [Arguments(
        OfNested,
        "SELECT s.id, (SELECT count(*) FROM app.seat s WHERE s.next = s.id) AS n FROM app.seat s"
    )]
    [Arguments(OfOne, "SELECT s.id, s.room FROM app.seat s WHERE s.room <> 'B'")]
    [Arguments(OfOne, "SELECT s.id, s.room FROM ONLY app.seat s WHERE s.room <> 'A'")]
    [Arguments(OfOne, "SELECT s.id, s.room FROM app.taken s WHERE s.room <> 'A'")]
    [Arguments(OfCount, "SELECT room, count(next) AS seats FROM app.seat GROUP BY room")]
    // 'count(g)' is an Int, and the count of PostgreSQL a bigint.
    [Arguments(
        "from s in Seat group s by s.room into g select { g.room; seats = count(g) }",
        "SELECT room, count(*) AS seats FROM app.seat GROUP BY room"
    )]
    [Arguments(OfColumn, "SELECT id, next AS place FROM app.seat")]
    [Arguments(OfView, "SELECT id, room FROM app.seat WHERE seat > 1")]
    // It reads the same, but it says other names of the columns, which is not told for sure.
    [Arguments(OfColumn, "SELECT x.a AS id, x.c AS place FROM app.seat x (a, b, c, d)")]
    public async Task What_reads_otherwise_is_another_view(string declared, string written)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await MakesAsync(database, written);

        await Assert
            .That(await RefusalAsync(database.DataSource, declared))
            .Contains("its query is another one");

        await Assert
            .That((await BaselineNotesAsync(database, declared)).Single())
            .Contains("another query");

        await Assert
            .That((await StatusWarningsAsync(database, declared)).Single())
            .Contains("another query");
    }

    [Test]
    public async Task Columns_that_changed_their_names_are_another_view()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await MakesAsync(database, "SELECT x.id, x.seat AS place FROM app.seat x");

        await database.ExecuteAsync(
            "ALTER VIEW app.of_hand RENAME COLUMN id TO other; ALTER VIEW app.of_hand RENAME COLUMN place TO id; "
                + "ALTER VIEW app.of_hand RENAME COLUMN other TO place"
        );

        await Assert
            .That(await RefusalAsync(database.DataSource, OfColumn))
            .Contains("its query is another one");
    }

    [Test]
    public async Task A_materialized_view_is_compared_alike()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesTablesAsync(database.DataSource);

        await database.ExecuteAsync(
            "CREATE MATERIALIZED VIEW app.of_hand AS SELECT x.id, x.room FROM app.seat x WHERE x.room <> 'A'"
        );

        var refusal = await RefusalAsync(database.DataSource, OfOne, "@materialized ");

        await Assert.That(refusal).IsNull();
    }

    // Before 16 the rule of a view names the view itself, and before 17 the places of its text.
    [Test]
    [Arguments("postgres:15-alpine")]
    [Arguments("postgres:16-alpine")]
    [Arguments("postgres:18-alpine")]
    public async Task Each_server_tells_the_same(string image)
    {
        await using var server = new PostgreSqlBuilder(image).Build();
        await server.StartAsync();
        await using var dataSource = GoodbPostgres.CreateDataSource(server.GetConnectionString());
        await AppliesTablesAsync(dataSource);

        await server.ExecScriptAsync(
            """
            CREATE VIEW app.of_hand WITH (security_invoker = true) AS SELECT   id, room FROM app.seat WHERE room <> 'B';
            """
        );

        await Assert
            .That(await RefusalAsync(dataSource, OfOne))
            .Contains("its query is another one");

        await server.ExecScriptAsync(
            """
            CREATE OR REPLACE VIEW app.of_hand WITH (security_invoker = true) AS SELECT   id, room FROM app.seat WHERE room <> 'A';
            """
        );

        await Assert.That(await RefusalAsync(dataSource, OfOne)).IsNull();
    }

    private static string Declared(string word, string query, string annotation = "") =>
        $"{word} {annotation}view app.OfHand {{ {query} }}";

    private static string LeftToAnother(string query) =>
        "external view app.OfHand { " + (query.Contains(".id") ? "id: Int" : "room: String") + " }";

    private static async Task MakesAsync(AppliedDatabase database, string query)
    {
        await AppliesTablesAsync(database.DataSource);

        await database.ExecuteAsync(
            $"CREATE VIEW app.of_hand WITH (security_invoker = true) AS {query}"
        );
    }

    private static async Task AppliesTablesAsync(Abstractions.Providers.IDataSource dataSource)
    {
        var report = await new MigrationApplier(dataSource, "1").ApplyAsync(Directory(Tables));

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task<string?> RefusalAsync(
        Abstractions.Providers.IDataSource dataSource,
        string query,
        string annotation = ""
    )
    {
        var report = await new MigrationApplier(dataSource, "1").ApplyAsync(
            Directory(Tables, LeftToAnother(query), Declared("adopt", query, annotation))
        );

        return report.Refusal?.Message;
    }

    private static async Task<IReadOnlyList<string>> BaselineNotesAsync(
        AppliedDatabase database,
        string query
    )
    {
        await database.ExecuteAsync("DROP TABLE goodb.migration_history");

        var report = await new MigrationRecorder(
            Directory(Tables, Declared("create", query)),
            database.DataSource,
            "1"
        ).BaselineAsync(through: 2);

        await Assert.That(report.Refusal?.Message).IsNull();

        return [.. report.Notes.Where(x => x.Contains("view"))];
    }

    private static async Task<IReadOnlyList<string>> StatusWarningsAsync(
        AppliedDatabase database,
        string query
    )
    {
        var status = await new MigrationStatusReader(
            Directory(Tables, Declared("create", query)).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences).IsEmpty();

        return status.Warnings;
    }
}
