using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>049: the tables of external entities are looked at, and never made, changed or dropped.</summary>
public sealed class ExternalEntityConformanceTests
{
    private const string Migration =
        "create module platform; create module academic; "
        + "external @table(\"operators\") entity platform.Operator { id: Int @primary; name: String; } "
        + "create entity academic.Menu { id: Int @primary; operator: platform.Operator; }";

    private const string PostgreSqlTable =
        "CREATE SCHEMA platform; CREATE TABLE platform.operators (id integer PRIMARY KEY, name varchar(80) NOT NULL); "
        + "INSERT INTO platform.operators VALUES (1, 'a')";

    private const string SqliteTable =
        "CREATE TABLE \"operators\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"name\" VARCHAR(80) NOT NULL); "
        + "INSERT INTO \"operators\" VALUES (1, 'a')";

    [Test]
    public async Task Without_the_external_table_postgresql_is_refused_before_anything_runs()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Migration))
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Refusal!.Message).Contains("table \"platform\".\"operators\"");
        await Assert.That(report.Applied).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM pg_namespace WHERE nspname IN ('academic', 'platform')"
                )
            )
            .IsEquivalentTo(["0"]);
    }

    [Test]
    public async Task A_column_of_another_type_or_missing_is_named_on_postgresql()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE TABLE platform.operators (id uuid PRIMARY KEY)"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Migration))
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");

        await Assert
            .That(report.Refusal!.Message)
            .Contains("column \"id\" of \"platform\".\"operators\" is uuid");

        await Assert
            .That(report.Refusal.Message)
            .Contains("column \"name\" of \"platform\".\"operators\"");
    }

    [Test]
    public async Task With_the_external_table_postgresql_is_given_the_rest_and_a_foreign_key()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(PostgreSqlTable);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Migration))
        );

        await Assert.That(report.Refusal).IsNull();
        await database.ExecuteAsync("INSERT INTO academic.menu VALUES (1, 1)");

        await Assert
            .That(async () =>
                await database.ExecuteAsync("INSERT INTO academic.menu VALUES (2, 9)")
            )
            .Throws<Exception>();
    }

    [Test]
    public async Task Status_and_baseline_say_what_the_postgresql_table_lacks()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE TABLE platform.operators (id integer PRIMARY KEY); "
                + "CREATE SCHEMA academic; CREATE TABLE academic.menu (id integer PRIMARY KEY, operator_id integer)"
        );

        var directory = Directory(("base", Migration));

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        var baseline = await new MigrationRecorder(
            directory,
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM436"]);
        await Assert.That(status.Divergences[0].Message).Contains("column \"name\"");
        await Assert.That(baseline.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(baseline.Refusal!.Message).Contains("column \"name\"");
        await Assert.That(baseline.Migrations).IsEmpty();
    }

    [Test]
    public async Task Sqlite_is_refused_and_then_given_the_rest()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var refused = await database.ApplyAsync(SqliteDirectory(Migration));

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(refused.Refusal!.Message).Contains("table \"operators\"");
        await Assert.That(refused.Applied).IsEmpty();

        await database.ExecuteAsync(SqliteTable);

        var applied = await database.ApplyAsync(SqliteDirectory(Migration));

        await Assert.That(applied.Refusal).IsNull();
        await database.ExecuteAsync("INSERT INTO \"academic.menu\" VALUES (1, 1)");
    }

    [Test]
    public async Task A_column_of_another_affinity_is_named_on_sqlite()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE TABLE \"operators\" (\"id\" TEXT PRIMARY KEY, \"name\" TEXT)"
        );

        var report = await database.ApplyAsync(SqliteDirectory(Migration));

        var status = await new MigrationStatusReader(
            SqliteDirectory(Migration).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");

        await Assert
            .That(report.Refusal!.Message)
            .Contains("column \"id\" of \"operators\" is TEXT");

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM436"]);
    }

    [Test]
    public async Task A_table_that_only_an_unrelated_migration_precedes_is_looked_at()
    {
        const string managed =
            "create module platform; "
            + "create entity platform.Operator { id: Int @primary; name: String; }";

        const string unrelated = "create entity platform.Other { id: Int @primary; }";

        const string external =
            "external entity platform.Operator { id: Int @primary; name: String; }";

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(("base", managed)));
        await database.ExecuteAsync("ALTER TABLE platform.operator DROP COLUMN name");

        var report = await applier.ApplyAsync(
            Directory(("base", managed), ("unrelated", unrelated), ("external", external))
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Applied).IsEmpty();
    }

    // 041 and 066: a default of the session or of a function is one of the column too, where the database has it.
    [Test]
    [Arguments("@default(\"x\")", true)]
    [Arguments("@default(make_code())", true)]
    [Arguments("@default(postgres_code())", false)]
    [Arguments("@default(session::code)", false)]
    public async Task A_column_without_the_default_of_the_declaration_is_named(
        string written,
        bool isOneOfSqlite
    )
    {
        var migration =
            "module platform; create module platform; create session code: String; "
            + "create function make_code(): String = \"make_code\"; "
            + "create function postgres_code(): String = postgres::\"make_code\"; "
            + $"external entity Operator {{ id: Int @primary; code: String {written}; }}";

        await using var postgres = await AppliedDatabase.CreateAsync();

        await postgres.ExecuteAsync(
            "CREATE FUNCTION make_code() RETURNS text LANGUAGE sql AS 'SELECT ''x'''; CREATE SCHEMA platform; "
                + "CREATE TABLE platform.operator (id integer PRIMARY KEY, code text NOT NULL)"
        );

        var applier = new MigrationApplier(postgres.DataSource, "1");
        var refused = await applier.ApplyAsync(Directory(("base", migration)));

        await postgres.ExecuteAsync(
            "ALTER TABLE platform.operator ALTER code SET DEFAULT make_code()"
        );

        var accepted = await applier.ApplyAsync(Directory(("base", migration)));

        await using var sqlite = SqliteAppliedDatabase.Create();

        await sqlite.ExecuteAsync(
            "CREATE TABLE \"platform.operator\" (\"id\" INTEGER PRIMARY KEY, \"code\" TEXT NOT NULL)"
        );

        var onSqlite = await sqlite.ApplyAsync(SqliteDirectory(("base", migration)));

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(refused.Refusal!.Message).Contains("\"code\"").And.Contains("no default");
        await Assert.That(accepted.Refusal).IsNull();
        await Assert.That(onSqlite.Refusal?.Code).IsEqualTo(isOneOfSqlite ? "ORM436" : null);
    }

    [Test]
    public async Task A_generated_column_fills_a_member_with_a_default_on_sqlite()
    {
        const string migration =
            "create module platform; "
            + "external entity platform.Operator { id: Int @primary; name: String @default(\"x\"); }";

        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE TABLE \"platform.operator\" (\"id\" INTEGER PRIMARY KEY, "
                + "\"name\" TEXT GENERATED ALWAYS AS ('x') VIRTUAL)"
        );

        var report = await database.ApplyAsync(SqliteDirectory(migration));

        await Assert.That(report.Refusal).IsNull();
    }
}
