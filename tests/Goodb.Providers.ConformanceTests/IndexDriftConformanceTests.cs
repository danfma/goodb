using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What the tests of indexes that differ ask of a database.</summary>
internal static class IndexDrift
{
    public static Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) => StatusAsync(database.DataSource, Directory(texts), PostgreSqlMigrationDatabase.Instance);

    public static Task<MigrationStatus> StatusAsync(
        SqliteAppliedDatabase database,
        params string[] texts
    ) => StatusAsync(database.DataSource, SqliteDirectory(texts), SqliteMigrationDatabase.Instance);

    private static async Task<MigrationStatus> StatusAsync(
        IDataSource dataSource,
        PreparedDirectory prepared,
        IMigrationDatabase database
    ) =>
        await new MigrationStatusReader(prepared.Directory, database).ReadAsync(
            dataSource,
            project: null
        );
}

/// <summary>
/// Feature 063: <c>status</c>, <c>apply</c> and <c>baseline</c> say an index of the migrations that a database lacks or
/// has as another one.
/// </summary>
public sealed class IndexDriftConformanceTests
{
    private const string Created = """
        create module shop;
        create         entity Sale { id: Int @primary; at: Int; code: String; deleted: Int; rules { unique(code, where: deleted == 0, name: "live_code"); index(at, code); } }
        """;

    private const string Added = "alter entity Sale { add index(deleted, name: \"by_deleted\"); }";

    [Test]
    public async Task PostgreSql_is_diverged_over_a_missing_index_and_over_another_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        await database.ExecuteAsync(
            "DROP INDEX shop.live_code; CREATE INDEX live_code ON shop.sale (code); DROP INDEX shop.sale_at_code_idx"
        );

        var status = await IndexDrift.StatusAsync(database, Created);
        var said = status.Divergences.Single();

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(said.Code).IsEqualTo("ORM574");

        await Assert
            .That(said.Message)
            .Contains(
                "\"shop\".\"sale\" does not have the index \"live_code\" as the migrations have it: "
                    + "it is not unique, and the declared one is; it has no condition, and the declared one has. "
                    + "Take away what holds the name, and run: CREATE UNIQUE INDEX \"live_code\""
            );

        await Assert
            .That(said.Message)
            .Contains(
                "\"sale_at_code_idx\" as the migrations have it: there is no such index. Run: CREATE INDEX"
            );
    }

    [Test]
    [Arguments("(code, at)", "its key is (code, at), and not (at, code)")]
    [Arguments("(at DESC, code)", "its key is (at desc, code), and not (at, code)")]
    [Arguments("(at NULLS FIRST, code)", "its key is (at nulls first, code), and not (at, code)")]
    [Arguments("((at + 1), code)", "its key is ((expression), code), and not (at, code)")]
    [Arguments("(at, code) INCLUDE (id)", "it includes (id), and not ()")]
    [Arguments("USING hash (at)", "its method is hash, and not btree")]
    [Arguments(
        "(at, code) WHERE at > 0",
        "it has a condition, and the declared one takes every row"
    )]
    public async Task PostgreSql_says_what_differs(string written, string difference)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        await database.ExecuteAsync(
            $"DROP INDEX shop.sale_at_code_idx; CREATE INDEX sale_at_code_idx ON shop.sale {written}"
        );

        var status = await IndexDrift.StatusAsync(database, Created);

        await Assert.That(status.Divergences.Single().Message).Contains(difference);
    }

    [Test]
    public async Task PostgreSql_says_an_index_that_is_not_valid_and_one_that_takes_nulls_for_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        await database.ExecuteAsync(
            "UPDATE pg_index SET indisvalid = false WHERE indexrelid = 'shop.sale_at_code_idx'::regclass; "
                + "DROP INDEX shop.live_code; "
                + "CREATE UNIQUE INDEX live_code ON shop.sale (code) NULLS NOT DISTINCT WHERE deleted = 0"
        );

        var said = (await IndexDrift.StatusAsync(database, Created)).Divergences.Single().Message;

        await Assert.That(said).Contains("it is not valid");

        await Assert
            .That(said)
            .Contains(
                "it is NULLS NOT DISTINCT, and the declared one is not; the conditions were not compared"
            );
    }

    [Test]
    public async Task PostgreSql_says_what_holds_the_name_of_an_index()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        await database.ExecuteAsync(
            "DROP INDEX shop.sale_at_code_idx, shop.live_code; CREATE TABLE shop.live_code (a int); "
                + "CREATE INDEX sale_at_code_idx ON shop.live_code (a)"
        );

        var said = (await IndexDrift.StatusAsync(database, Created)).Divergences.Single().Message;

        await Assert.That(said).Contains("what has the name is no index");
        await Assert.That(said).Contains("the index of that name is on \"live_code\"");
    }

    [Test]
    public async Task Sqlite_is_diverged_over_a_missing_index_and_over_another_one()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Created);

        await database.ExecuteAsync(
            "DROP INDEX live_code; CREATE INDEX live_code ON \"shop.sale\" (code); "
                + "DROP INDEX \"shop.sale_at_code_idx\""
        );

        var status = await IndexDrift.StatusAsync(database, Created);
        var said = status.Divergences.Single();

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(said.Code).IsEqualTo("ORM574");

        await Assert
            .That(said.Message)
            .Contains("it is not unique, and the declared one is; it has no condition");

        await Assert.That(said.Message).Contains("there is no such index. Run: CREATE INDEX");

        await database.ExecuteAsync(
            "CREATE INDEX \"shop.sale_at_code_idx\" ON \"shop.sale\" (at DESC, (code || 'a'))"
        );

        await Assert
            .That((await IndexDrift.StatusAsync(database, Created)).Divergences.Single().Message)
            .Contains("its key is (at desc, (expression)), and not (at, code)");
    }

    [Test]
    public async Task Apply_warns_of_an_index_that_is_gone_once_it_ran()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, Created);
        await sqlite.AppliesAsync(Created);

        await database.ExecuteAsync("DROP INDEX shop.live_code");
        await sqlite.ExecuteAsync("DROP INDEX live_code");

        var report = await ApplyAsync(database, Created, Added);
        var sqliteReport = await sqlite.ApplyAsync(Created, Added);

        await Assert.That(report.Notes.Single()).Contains("\"live_code\"");
        await Assert.That(sqliteReport.Notes.Single()).Contains("\"live_code\"");
    }

    [Test]
    public async Task Baseline_warns_of_what_it_records_and_mark_looks_at_nothing()
    {
        const string tables =
            "CREATE SCHEMA shop; CREATE TABLE shop.sale (id int NOT NULL CONSTRAINT sale_pkey PRIMARY KEY, "
            + "at int NOT NULL, code text NOT NULL, deleted int NOT NULL)";

        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(tables);

        var recorder = new MigrationRecorder(Directory(Created, Added), database.DataSource, "1");
        var baseline = await recorder.BaselineAsync(through: 1);
        var marked = await recorder.MarkAppliedAsync("2");

        await Assert.That(baseline.Refusal?.Message).IsNull();
        await Assert
            .That(baseline.Notes.Count(x => x.Contains("there is no such index")))
            .IsEqualTo(2);
        await Assert.That(string.Join('\n', baseline.Notes)).DoesNotContain("by_deleted");
        await Assert.That(marked.Notes.Single()).DoesNotContain("by_deleted");
    }

    // 063 + 078: an existing index whose condition uses '??' compares cleanly when present and reports ORM574 when not.
    [Test]
    public async Task An_index_with_coalesce_in_where_is_up_to_date_and_reports_drift_when_missing_or_changed()
    {
        const string created = """
            create module shop;
            create
            entity Sale { id: Int @primary; code: String; level: Int?; rules { unique(code, where: (level ?? 0) > 0, name: "live_level"); } }
            """;

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(postgres, created);
        await sqlite.AppliesAsync(created);

        await Assert
            .That((await IndexDrift.StatusAsync(postgres, created)).Standing)
            .IsEqualTo(Standing.UpToDate);
        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, created)).Standing)
            .IsEqualTo(Standing.UpToDate);

        // Replace with a non-partial index of the same name: both databases report ORM574 with COALESCE in the SQL.
        await postgres.ExecuteAsync(
            "DROP INDEX shop.live_level; CREATE UNIQUE INDEX live_level ON shop.sale (code)"
        );
        await sqlite.ExecuteAsync(
            "DROP INDEX live_level; CREATE UNIQUE INDEX live_level ON \"shop.sale\" (code)"
        );

        var pgStatus = await IndexDrift.StatusAsync(postgres, created);
        var sqStatus = await IndexDrift.StatusAsync(sqlite, created);

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Single().Code).IsEqualTo("ORM574");
        await Assert.That(sqStatus.Divergences.Single().Code).IsEqualTo("ORM574");
        await Assert.That(pgStatus.Divergences.Single().Message).Contains("COALESCE");
        await Assert.That(sqStatus.Divergences.Single().Message).Contains("COALESCE");
    }

    [Test]
    public async Task PostgreSql_compares_partial_index_condition_and_warns_only_when_it_differs()
    {
        const string created = """
            create module shop;
            create
            entity Sale { id: Int @primary; code: String; deleted: Int; rules { unique(code, where: deleted == 0 && code != "", name: "live_code"); } }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, created);

        // Same condition written in another way: PostgreSQL normalizes both to the same pg_get_expr -> no warning.
        await database.ExecuteAsync(
            "DROP INDEX shop.live_code; "
                + "CREATE UNIQUE INDEX live_code ON shop.sale (code) "
                + "WHERE (deleted = (0)::integer AND code != ''::text)"
        );

        var equivalent = await IndexDrift.StatusAsync(database, created);

        await Assert.That(equivalent.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(equivalent.Divergences).IsEmpty();
        await Assert.That(equivalent.Warnings).IsEmpty();

        // Different condition: warns without failing or setting Standing.Diverged.
        await database.ExecuteAsync(
            "DROP INDEX shop.live_code; "
                + "CREATE UNIQUE INDEX live_code ON shop.sale (code) WHERE deleted = 1 AND code <> ''"
        );

        var different = await IndexDrift.StatusAsync(database, created);

        await Assert.That(different.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(different.Divergences).IsEmpty();

        await Assert
            .That(different.Warnings.Single())
            .Contains("\"live_code\"")
            .And.Contains("deleted = 1")
            .And.Contains("deleted = 0");

        // Nothing temporary was left in the database.
        var leftovers = await database.RowsAsync(
            "SELECT relname::text FROM pg_catalog.pg_class WHERE relname LIKE 'goodb_p_%' OR relname LIKE 'goodb_i_%'"
        );

        await Assert.That(leftovers).IsEmpty();
    }

    [Test]
    public async Task PostgreSql_says_partial_index_condition_was_not_compared_without_temp_privilege()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        var builder = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        var role = $"goodb_notemp_{Guid.NewGuid():N}"[..28];

        await database.ExecuteAsync(
            $"CREATE ROLE \"{role}\" LOGIN PASSWORD 'secret' NOSUPERUSER NOBYPASSRLS; "
                + $"REVOKE TEMP ON DATABASE \"{builder.Database}\" FROM PUBLIC; "
                + $"REVOKE TEMP ON DATABASE \"{builder.Database}\" FROM \"{role}\"; "
                + $"GRANT USAGE ON SCHEMA goodb, shop TO \"{role}\"; "
                + $"GRANT SELECT ON goodb.migration_history TO \"{role}\";"
        );

        builder.Username = role;
        builder.Password = "secret";

        await using var roleDataSource = GoodbPostgres.CreateDataSource(builder.ConnectionString);

        var status = await new MigrationStatusReader(
            Directory(Created).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(roleDataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();

        await Assert
            .That(status.Warnings.Single())
            .Contains("\"live_code\"")
            .And.Contains("was not compared")
            .And.Contains("temporary table");
    }

    [Test]
    public async Task Sqlite_compares_partial_index_condition_by_tokens_and_warns_only_when_it_differs()
    {
        const string created = """
            create module shop;
            create
            entity Sale { id: Int @primary; code: String; deleted: Int; rules { unique(code, where: deleted == 0 && code != "", name: "live_code"); } }
            """;

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(created);

        // Same condition written differently (outer parens, unquoted columns, case, !=, comments, trailing ';'): no warning.
        await sqlite.ExecuteAsync(
            "DROP INDEX live_code; "
                + "CREATE UNIQUE INDEX live_code ON \"shop.sale\" (code) "
                + "WHERE (DELETED = 0 and code != '' /* live */);"
        );

        var equivalent = await IndexDrift.StatusAsync(sqlite, created);

        await Assert.That(equivalent.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(equivalent.Divergences).IsEmpty();
        await Assert.That(equivalent.Warnings).IsEmpty();

        // Different condition: warns without failing or setting Standing.Diverged.
        await sqlite.ExecuteAsync(
            "DROP INDEX live_code; "
                + "CREATE UNIQUE INDEX live_code ON \"shop.sale\" (code) WHERE deleted = 1 AND code <> ''"
        );

        var different = await IndexDrift.StatusAsync(sqlite, created);

        await Assert.That(different.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(different.Divergences).IsEmpty();

        await Assert
            .That(different.Warnings.Single())
            .Contains("\"live_code\"")
            .And.Contains("deleted = 1 AND code <> ''")
            .And.Contains("\"deleted\" = 0 AND \"code\" <> ''");
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    )
    {
        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(texts));

        await Assert.That(report.Refusal?.Message).IsNull();

        return report;
    }
}
