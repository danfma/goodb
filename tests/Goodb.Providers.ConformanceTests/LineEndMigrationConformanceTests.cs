using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 090: applied migrations written with trailing <c>;</c> stay valid without changing their hash, match schemas
/// written without <c>;</c>, and applied files whose text is rewritten re-record via <c>mark --forget</c> and
/// <c>mark --applied</c> on both PostgreSQL and SQLite without touching tables or rows.
/// </summary>
public sealed class LineEndMigrationConformanceTests
{
    private const string BaseWithSemicolons = """
        create module app;
        create entity app.Item {
          id: Int @primary;
          code: String @unique;
        }
        """;

    private const string BaseWithoutSemicolons = """
        create module app
        create entity app.Item {
          id: Int @primary
          code: String @unique
        }
        """;

    private const string SeedWithSemicolons = """
        module app;
        insert Item i { i.id = 1; i.code = "A"; };
        """;

    private const string SeedWithoutSemicolons = """
        module app
        insert Item i {
          i.id = 1
          i.code = "A"
        }
        """;

    private const string AddTagWithSemicolons = """
        module app;
        alter entity Item {
          add tag: String?;
        }
        """;

    private const string AddNoteWithoutSemicolons = """
        module app
        alter entity Item {
          add note: String?
        }
        """;

    private const string SchemaWithoutSemicolons = """
        module app

        entity Item {
          id: Int @primary
          code: String @unique
        }
        """;

    private const string SchemaWithTagWithoutSemicolons = """
        module app

        entity Item {
          id: Int @primary
          code: String @unique
          tag: String?
        }
        """;

    private const string SchemaWithNoteWithoutSemicolons = """
        module app

        entity Item {
          id: Int @primary
          code: String @unique
          note: String?
        }
        """;

    [Test]
    public async Task Old_applied_migrations_with_semicolons_stay_up_to_date_and_match_schema_without_semicolons_on_postgresql()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var initial = Directory(("base", BaseWithSemicolons), ("seed", SeedWithSemicolons));
        var applier = new MigrationApplier(database.DataSource, "1");

        var firstApply = await applier.ApplyAsync(initial);

        await Assert.That(firstApply.Refusal).IsNull();
        await Assert.That(firstApply.Applied).IsEquivalentTo(["0001_base", "0002_seed"]);

        var status = await new MigrationStatusReader(
            initial.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithoutSemicolons));

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
        await Assert.That(status.Drift).IsEmpty();

        var secondApply = await applier.ApplyAsync(initial);

        await Assert.That(secondApply.Refusal).IsNull();
        await Assert.That(secondApply.Applied).IsEmpty();

        // A new migration written without semicolons applies cleanly on top of the old applied files.
        var extended = Directory(
            ("base", BaseWithSemicolons),
            ("seed", SeedWithSemicolons),
            ("add_note", AddNoteWithoutSemicolons)
        );

        var thirdApply = await applier.ApplyAsync(extended);

        await Assert.That(thirdApply.Refusal).IsNull();
        await Assert.That(thirdApply.Applied).IsEquivalentTo(["0003_add_note"]);

        var afterExtend = await new MigrationStatusReader(
            extended.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithNoteWithoutSemicolons));

        await Assert.That(afterExtend.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(afterExtend.Drift).IsEmpty();

        var rows = await PostgresRowsAsync(
            database.ConnectionString,
            "SELECT id || '|' || code || '|' || COALESCE(note, 'NULL') FROM \"app\".\"item\" ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1|A|NULL"]);
    }

    [Test]
    public async Task Rewritten_applied_migration_re_records_without_touching_tables_or_rows_on_postgresql()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var original = Directory(
            ("base", BaseWithSemicolons),
            ("seed", SeedWithSemicolons),
            ("add_tag", AddTagWithSemicolons)
        );

        var applier = new MigrationApplier(database.DataSource, "1");
        var firstApply = await applier.ApplyAsync(original);

        await Assert.That(firstApply.Refusal).IsNull();

        await ExecutePostgresAsync(
            database.ConnectionString,
            "INSERT INTO \"app\".\"item\" (id, code, tag) VALUES (2, 'B', 'live')"
        );

        // Rewriting an applied migration changes its hash and is detected as ORM240.
        var rewritten = Directory(
            ("base", BaseWithSemicolons),
            ("seed", SeedWithoutSemicolons),
            ("add_tag", AddTagWithSemicolons)
        );

        var diverged = await new MigrationStatusReader(
            rewritten.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithTagWithoutSemicolons));

        await Assert.That(diverged.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(diverged.Divergences.Select(x => x.Code)).Contains("ORM240");

        var refused = await applier.ApplyAsync(rewritten);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM240");
        await Assert.That(refused.Applied).IsEmpty();

        // Forget in reverse order and mark applied in forward order without running any SQL.
        var recorder = new MigrationRecorder(rewritten, database.DataSource, "1");

        await Assert.That((await recorder.ForgetAsync("0003_add_tag")).Refusal).IsNull();
        await Assert.That((await recorder.ForgetAsync("0002_seed")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0002_seed")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0003_add_tag")).Refusal).IsNull();

        var recovered = await new MigrationStatusReader(
            rewritten.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithTagWithoutSemicolons));

        await Assert.That(recovered.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(recovered.Divergences).IsEmpty();
        await Assert.That(recovered.Pending).IsEmpty();
        await Assert.That(recovered.Drift).IsEmpty();

        var afterRecoveryApply = await applier.ApplyAsync(rewritten);

        await Assert.That(afterRecoveryApply.Refusal).IsNull();
        await Assert.That(afterRecoveryApply.Applied).IsEmpty();

        var rows = await PostgresRowsAsync(
            database.ConnectionString,
            "SELECT id || '|' || code || '|' || COALESCE(tag, 'NULL') FROM \"app\".\"item\" ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1|A|NULL", "2|B|live"]);
    }

    [Test]
    public async Task Old_applied_migrations_with_semicolons_stay_up_to_date_and_match_schema_without_semicolons_on_sqlite()
    {
        await using var database = SqliteAppliedDatabase.Create();
        var initial = SqliteDirectory(("base", BaseWithSemicolons), ("seed", SeedWithSemicolons));

        var applier = new MigrationApplier(database.DataSource, SqliteAppliedDatabase.ToolVersion);
        var firstApply = await applier.ApplyAsync(initial);

        await Assert.That(firstApply.Refusal).IsNull();
        await Assert.That(firstApply.Applied).IsEquivalentTo(["0001_base", "0002_seed"]);

        var status = await new MigrationStatusReader(
            initial.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithoutSemicolons));

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
        await Assert.That(status.Drift).IsEmpty();

        var secondApply = await applier.ApplyAsync(initial);

        await Assert.That(secondApply.Refusal).IsNull();
        await Assert.That(secondApply.Applied).IsEmpty();

        // A new migration written without semicolons applies cleanly on top of the old applied files.
        var extended = SqliteDirectory(
            ("base", BaseWithSemicolons),
            ("seed", SeedWithSemicolons),
            ("add_note", AddNoteWithoutSemicolons)
        );

        var thirdApply = await applier.ApplyAsync(extended);

        await Assert.That(thirdApply.Refusal).IsNull();
        await Assert.That(thirdApply.Applied).IsEquivalentTo(["0003_add_note"]);

        var afterExtend = await new MigrationStatusReader(
            extended.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithNoteWithoutSemicolons));

        await Assert.That(afterExtend.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(afterExtend.Drift).IsEmpty();

        var rows = await database.RowsAsync(
            "SELECT id || '|' || code || '|' || COALESCE(note, 'NULL') FROM \"app.item\" ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1|A|NULL"]);
    }

    [Test]
    public async Task Rewritten_applied_migration_re_records_without_touching_tables_or_rows_on_sqlite()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var original = SqliteDirectory(
            ("base", BaseWithSemicolons),
            ("seed", SeedWithSemicolons),
            ("add_tag", AddTagWithSemicolons)
        );

        var applier = new MigrationApplier(database.DataSource, SqliteAppliedDatabase.ToolVersion);
        var firstApply = await applier.ApplyAsync(original);

        await Assert.That(firstApply.Refusal).IsNull();

        await database.ExecuteAsync(
            "INSERT INTO \"app.item\" (id, code, tag) VALUES (2, 'B', 'live')"
        );

        // Rewriting an applied migration changes its hash and is detected as ORM240.
        var rewritten = SqliteDirectory(
            ("base", BaseWithSemicolons),
            ("seed", SeedWithoutSemicolons),
            ("add_tag", AddTagWithSemicolons)
        );

        var diverged = await new MigrationStatusReader(
            rewritten.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithTagWithoutSemicolons));

        await Assert.That(diverged.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(diverged.Divergences.Select(x => x.Code)).Contains("ORM240");

        var refused = await applier.ApplyAsync(rewritten);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM240");
        await Assert.That(refused.Applied).IsEmpty();

        // Forget in reverse order and mark applied in forward order without running any SQL.
        var recorder = new MigrationRecorder(
            rewritten,
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        );

        await Assert.That((await recorder.ForgetAsync("0003_add_tag")).Refusal).IsNull();
        await Assert.That((await recorder.ForgetAsync("0002_seed")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0002_seed")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0003_add_tag")).Refusal).IsNull();

        var recovered = await new MigrationStatusReader(
            rewritten.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithTagWithoutSemicolons));

        await Assert.That(recovered.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(recovered.Divergences).IsEmpty();
        await Assert.That(recovered.Pending).IsEmpty();
        await Assert.That(recovered.Drift).IsEmpty();

        var afterRecoveryApply = await applier.ApplyAsync(rewritten);

        await Assert.That(afterRecoveryApply.Refusal).IsNull();
        await Assert.That(afterRecoveryApply.Applied).IsEmpty();

        var rows = await database.RowsAsync(
            "SELECT id || '|' || code || '|' || COALESCE(tag, 'NULL') FROM \"app.item\" ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1|A|NULL", "2|B|live"]);
    }

    [Test]
    public async Task Converted_first_migration_is_recorded_again_by_forgetting_all_from_the_last_one_on_postgresql()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var original = Directory(("base", BaseWithSemicolons), ("seed", SeedWithSemicolons));
        var applier = new MigrationApplier(database.DataSource, "1");

        await Assert.That((await applier.ApplyAsync(original)).Refusal).IsNull();

        await database.RowsAsync(
            "INSERT INTO \"app\".\"item\" (id, code) VALUES (2, 'B') RETURNING id"
        );

        var history = "SELECT name FROM goodb.migration_history ORDER BY position";
        var recorded = string.Join(",", await database.RowsAsync(history));

        // Only the first one changes, and the second one needs what it creates.
        var converted = Directory(("base", BaseWithoutSemicolons), ("seed", SeedWithSemicolons));

        await Assert.That((await applier.ApplyAsync(converted)).Refusal?.Code).IsEqualTo("ORM240");

        var recorder = new MigrationRecorder(converted, database.DataSource, "1");

        await Assert.That((await recorder.ForgetAsync("0002_seed")).Refusal).IsNull();
        await Assert.That((await recorder.ForgetAsync("0001_base")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0001_base")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0002_seed")).Refusal).IsNull();

        await Assert.That(string.Join(",", await database.RowsAsync(history))).IsEqualTo(recorded);

        var status = await new MigrationStatusReader(
            converted.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithoutSemicolons));

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();

        var extended = Directory(
            ("base", BaseWithoutSemicolons),
            ("seed", SeedWithSemicolons),
            ("add_note", AddNoteWithoutSemicolons)
        );

        var third = await applier.ApplyAsync(extended);

        await Assert.That(third.Refusal).IsNull();
        await Assert.That(third.Applied).IsEquivalentTo(["0003_add_note"]);

        var rows = await database.RowsAsync(
            "SELECT id || '|' || code || '|' || COALESCE(note, 'NULL') FROM \"app\".\"item\" ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1|A|NULL", "2|B|NULL"]);
    }

    [Test]
    public async Task Converted_first_migration_is_recorded_again_by_forgetting_all_from_the_last_one_on_sqlite()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var original = SqliteDirectory(("base", BaseWithSemicolons), ("seed", SeedWithSemicolons));
        var applier = new MigrationApplier(database.DataSource, SqliteAppliedDatabase.ToolVersion);

        await Assert.That((await applier.ApplyAsync(original)).Refusal).IsNull();

        await database.ExecuteAsync("INSERT INTO \"app.item\" (id, code) VALUES (2, 'B')");

        var history = "SELECT name FROM goodb_migration_history ORDER BY position";
        var recorded = string.Join(",", await database.RowsAsync(history));

        // Only the first one changes, and the second one needs what it creates.
        var converted = SqliteDirectory(
            ("base", BaseWithoutSemicolons),
            ("seed", SeedWithSemicolons)
        );

        await Assert.That((await applier.ApplyAsync(converted)).Refusal?.Code).IsEqualTo("ORM240");

        var recorder = new MigrationRecorder(
            converted,
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        );

        await Assert.That((await recorder.ForgetAsync("0002_seed")).Refusal).IsNull();
        await Assert.That((await recorder.ForgetAsync("0001_base")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0001_base")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("0002_seed")).Refusal).IsNull();

        await Assert.That(string.Join(",", await database.RowsAsync(history))).IsEqualTo(recorded);

        var status = await new MigrationStatusReader(
            converted.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(SchemaWithoutSemicolons));

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();

        var extended = SqliteDirectory(
            ("base", BaseWithoutSemicolons),
            ("seed", SeedWithSemicolons),
            ("add_note", AddNoteWithoutSemicolons)
        );

        var third = await applier.ApplyAsync(extended);

        await Assert.That(third.Refusal).IsNull();
        await Assert.That(third.Applied).IsEquivalentTo(["0003_add_note"]);

        var rows = await database.RowsAsync(
            "SELECT id || '|' || code || '|' || COALESCE(note, 'NULL') FROM \"app.item\" ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1|A|NULL", "2|B|NULL"]);
    }

    private static IReadOnlyList<SchemaSource> ProjectOf(string schema) =>
        [new("app.goql", schema, "snake_case")];

    private static async Task ExecutePostgresAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> PostgresRowsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
