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

/// <summary>
/// Feature 125: an <c>insert</c> leaves a member with a default to its table, so <c>status</c>, <c>apply</c> and
/// <c>baseline</c> say when the table has no such <c>DEFAULT</c>, or another one (<c>ORM645</c>).
/// </summary>
public sealed class DefaultDriftConformanceTests
{
    private const string Notes = """
        create module app
        create function swapped(text: String, old: String, by: String): String = postgres::"pg_catalog.replace", sqlite::"replace"
        create entity Note {
          id: Int @primary
          kind: String @default("plain")
          mood: String? @default("it's fine")
          size: Int @default(3)
          price: Decimal @default(1.5)
          open: Bool @default(true)
          code: String @default(swapped("a-b", "-", "+"))
          tags: List<String>
          labels: Map<String, String>
          created_at: DateTime @default(now())
          version: Int @concurrency
        }
        """;

    private const string Tags = """
        create module app
        external @table("tags") entity app.Tag { id: Int @primary; kind: String @default("plain"); mood: String? @default("calm") }
        """;

    private const string OtherDefaultOfKind = "has another DEFAULT for \"kind\"";

    private const string AdoptedColumns = """
        "id" integer NOT NULL CONSTRAINT note_pkey PRIMARY KEY, "version" integer NOT NULL
        """;

    private static readonly (string Column, string Sql)[] OfPostgreSql =
    [
        ("kind", "'plain'"),
        ("mood", "'it''s fine'"),
        ("size", "3"),
        ("price", "'1.5'"),
        ("open", "TRUE"),
        (
            "code",
            "\"pg_catalog\".\"replace\"(CAST('a-b' AS text), CAST('-' AS text), CAST('+' AS text))"
        ),
        ("tags", "'{}'"),
        ("labels", "'{}'"),
        ("created_at", "now()"),
    ];

    [Test]
    public async Task A_table_that_the_migrations_made_has_each_default_on_both_databases()
    {
        await using var databases = await BothAsync.CreateAsync();

        await Assert.That((await ApplyAsync(databases.PostgreSql, Notes)).Notes).IsEmpty();
        await Assert.That((await databases.Sqlite.ApplyAsync(Notes)).Notes).IsEmpty();
        await ExpectUpToDate(databases, Notes);
    }

    [Test]
    public async Task A_column_that_a_migration_adds_to_rows_or_changes_has_its_default_on_both_databases()
    {
        const string first = """
            create module app
            create function swapped(text: String, old: String, by: String): String = postgres::"pg_catalog.replace", sqlite::"replace"
            create entity Note { id: Int @primary; kind: String(20) @default("plain"); size: Int @default(1); mood: String }
            """;

        const string second = """
            alter entity app.Note {
              add created_at: DateTime @default(now())
              add seen_at: DateTime? @default(now())
              add code: String @default(swapped("a-b", "-", "+"))
              add tags: List<String>
              add level: Int @default(2) = 9
              alter kind: String @default("plain")
              alter size: Long @default(1)
              alter mood: String @default("calm")
            }
            """;

        await using var databases = await BothAsync.CreateAsync();
        await ApplyAsync(databases.PostgreSql, first);
        await databases.Sqlite.AppliesAsync(first);

        await databases.PostgreSql.ExecuteAsync("INSERT INTO app.note (id, mood) VALUES (1, 'x')");
        await databases.Sqlite.ExecuteAsync("INSERT INTO \"app.note\" (id, mood) VALUES (1, 'x')");

        var report = await ApplyAsync(databases.PostgreSql, first, second);
        await Assert.That(report.Refusal?.Message).IsNull();
        await databases.Sqlite.AppliesAsync(first, second);

        await ExpectUpToDate(databases, first, second);
    }

    // The column was made when the function had another name, and it has the default of the one that is declared now.
    [Test]
    public async Task A_function_that_gets_another_name_is_that_of_the_default_on_both_databases()
    {
        const string first = """
            create module app
            create function sized(value: Int): Int = postgres::"pg_catalog.abs", sqlite::"abs"
            create entity Note { id: Int @primary; size: Int @default(sized(-3)) }
            """;

        const string second = """
            module app
            alter function sized(value: Int): Int = postgres::"pg_catalog.int4up", sqlite::"sign"
            insert Note n { n.id = 1 }
            """;

        await using var databases = await BothAsync.CreateAsync();
        await ApplyAsync(databases.PostgreSql, first, second);
        await databases.Sqlite.AppliesAsync(first, second);

        await ExpectUpToDate(databases, first, second);

        await Assert
            .That(await databases.PostgreSql.RowsAsync("SELECT size::text FROM app.note"))
            .IsEquivalentTo(["-3"]);

        await Assert
            .That(await databases.Sqlite.RowsAsync("SELECT CAST(size AS TEXT) FROM \"app.note\""))
            .IsEquivalentTo(["-1"]);
    }

    [Test]
    public async Task PostgreSql_says_each_default_that_is_dropped_and_what_gives_it_back()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);

        foreach (var (column, sql) in OfPostgreSql)
        {
            await database.ExecuteAsync($"ALTER TABLE app.note ALTER COLUMN {column} DROP DEFAULT");

            var message = await OnlyDifferenceAsync(database, Notes);

            var remedy =
                $"ALTER TABLE \"app\".\"note\" ALTER COLUMN \"{column}\" SET DEFAULT {sql};";

            await Assert
                .That(message)
                .Contains($"\"app\".\"note\" has no DEFAULT for \"{column}\"")
                .And.Contains(remedy);

            await database.ExecuteAsync(remedy);

            await Assert
                .That((await StatusAsync(database, Notes)).Standing)
                .IsEqualTo(Standing.UpToDate);
        }
    }

    [Test]
    public async Task The_version_of_a_row_needs_no_default()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);
        await database.ExecuteAsync("ALTER TABLE app.note ALTER COLUMN version DROP DEFAULT");

        await Assert
            .That((await StatusAsync(database, Notes)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task PostgreSql_takes_a_default_that_gives_the_same_value_for_the_same_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"""
            CREATE SCHEMA app;
            CREATE DOMAIN app.size AS integer DEFAULT 3;
            CREATE TABLE app.note ({AdoptedColumns},
              kind varchar(10) NOT NULL DEFAULT 'plain',
              mood text DEFAULT 'it''s fine'::varchar,
              size app.size NOT NULL,
              price numeric(10, 2) NOT NULL DEFAULT 1.50,
              open boolean NOT NULL DEFAULT 't',
              code text NOT NULL DEFAULT replace('a-b', '-', '+'),
              tags text[] NOT NULL DEFAULT ARRAY[]::text[],
              labels jsonb NOT NULL DEFAULT '{"{ }"}'::jsonb,
              created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP::timestamp(6) with time zone)
            """
        );

        await BaselineAsync(database);

        var status = await StatusAsync(database, Notes);

        await Assert.That(status.Divergences.Select(x => x.Message)).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    [Arguments("kind", "'other'")]
    [Arguments("kind", "CURRENT_USER")]
    [Arguments("size", "nextval('app.sizes')")]
    [Arguments("code", "replace('a-b', '-', '*')")]
    [Arguments("tags", "'{a}'")]
    [Arguments("created_at", "clock_timestamp()")]
    [Arguments("created_at", "'2027-01-01Z'")]
    [Arguments("created_at", "app.now()")]
    [Arguments("kind", "'plain'::app.word")]
    [Arguments("size", "app.numeric(3)")]
    [Arguments("size", "3 OPERATOR(app.-) 0")]
    [Arguments("kind", "'plain'::text - 1")]
    [Arguments("kind", "'plain'::zone")]
    public async Task PostgreSql_says_a_default_that_is_another_one(string column, string other)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);

        await database.ExecuteAsync(
            $"""
            CREATE SEQUENCE app.sizes;
            CREATE FUNCTION app.now() RETURNS timestamptz LANGUAGE sql
              AS $$ SELECT pg_catalog.now() FROM nextval('app.sizes') $$;
            CREATE FUNCTION app.numeric(integer) RETURNS integer LANGUAGE sql
              AS $$ SELECT $1 FROM nextval('app.sizes') $$;
            CREATE FUNCTION app.less(integer, integer) RETURNS integer LANGUAGE sql
              AS $$ SELECT $1 FROM nextval('app.sizes') $$;
            CREATE OPERATOR app.- (FUNCTION = app.less, LEFTARG = integer, RIGHTARG = integer);
            CREATE FUNCTION app.cut(text, integer) RETURNS text LANGUAGE sql
              AS $$ SELECT $1 FROM nextval('app.sizes') $$;
            CREATE OPERATOR public.- (FUNCTION = app.cut, LEFTARG = text, RIGHTARG = integer);
            CREATE DOMAIN public.zone AS text CHECK (nextval('app.sizes') > 0);
            CREATE DOMAIN app.word AS text CHECK (nextval('app.sizes') > 0);
            ALTER TABLE app.note ALTER COLUMN {column} SET DEFAULT {other}
            """
        );

        await Assert
            .That(await OnlyDifferenceAsync(database, Notes))
            .Contains($"\"app\".\"note\" has another DEFAULT for \"{column}\"")
            .And.Contains($"ALTER COLUMN \"{column}\" SET DEFAULT");

        // Nothing that the table would call for a row was called to compare it.
        await Assert
            .That(await database.RowsAsync("SELECT is_called::text FROM app.sizes"))
            .IsEquivalentTo(["false"]);
    }

    // A cast to the type with its size would cut both to the same text.
    [Test]
    public async Task PostgreSql_says_a_default_that_only_the_size_of_the_column_makes_the_same()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);

        await database.ExecuteAsync(
            """
            ALTER TABLE app.note ALTER COLUMN kind DROP DEFAULT, ALTER COLUMN kind TYPE varchar(4);
            ALTER TABLE app.note ALTER COLUMN kind SET DEFAULT 'plai'
            """
        );

        await Assert
            .That(await OnlyDifferenceAsync(database, Notes))
            .Contains("another DEFAULT for \"kind\"");
    }

    [Test]
    public async Task Apply_and_baseline_say_a_default_that_is_missing_and_do_not_stop_for_it()
    {
        const string second = "create entity app.Other { id: Int @primary }";

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);
        await database.ExecuteAsync("ALTER TABLE app.note ALTER COLUMN mood DROP DEFAULT");

        var applied = await ApplyAsync(database, Notes, second);

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Applied.Count).IsEqualTo(1);
        await Assert.That(applied.Notes.Single()).Contains("has no DEFAULT for \"mood\"");

        await database.ExecuteAsync("DROP TABLE goodb.migration_history");

        var recorded = await new MigrationRecorder(
            Directory(Notes, second),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync(through: 2);

        await Assert.That(recorded.Refusal).IsNull();

        await Assert
            .That(recorded.Notes.Single(x => x.Contains("DEFAULT", StringComparison.Ordinal)))
            .Contains("has no DEFAULT for \"mood\"");
    }

    [Test]
    public async Task Sqlite_takes_a_default_that_gives_the_same_value_for_the_same_one()
    {
        await using var database = await AdoptedSqliteAsync(
            """
            kind TEXT NOT NULL DEFAULT "plain", mood TEXT DEFAULT ('it''s ' || 'fine'),
            size INTEGER NOT NULL DEFAULT '3', price TEXT NOT NULL DEFAULT 1.50, open INTEGER NOT NULL DEFAULT TRUE,
            code TEXT NOT NULL DEFAULT (REPLACE( 'a-b', '-', '+' )), tags TEXT NOT NULL DEFAULT ('[]'),
            labels TEXT NOT NULL DEFAULT '{}',
            created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%d %H:%M:%f', 'now') || '000')
            """
        );

        var status = await StatusAsync(database, Notes);

        await Assert.That(status.Divergences.Select(x => x.Message)).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    public async Task Sqlite_says_a_default_that_is_missing_or_is_another_one()
    {
        await using var database = await AdoptedSqliteAsync(
            """
            kind TEXT NOT NULL DEFAULT other, mood TEXT, size INTEGER NOT NULL DEFAULT (abs(3)),
            price TEXT NOT NULL DEFAULT '1.5', open INTEGER NOT NULL DEFAULT 0,
            code TEXT NOT NULL DEFAULT (replace('a-b', '-', '*')), tags TEXT NOT NULL DEFAULT '[]',
            labels TEXT NOT NULL DEFAULT '{}', created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            """
        );

        var status = await StatusAsync(database, Notes);

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var lines = status.Divergences.Single().Message.Split('\n');

        await Assert.That(lines.Length).IsEqualTo(6);

        await Assert
            .That(lines.Single(x => x.Contains("\"mood\"", StringComparison.Ordinal)))
            .Contains("\"app.note\" has no DEFAULT for \"mood\"")
            .And.Contains("rebuild \"app.note\" with DEFAULT 'it''s fine' on its column \"mood\"");

        foreach (var column in new[] { "kind", "size", "open", "code", "created_at" })
        {
            await Assert
                .That(
                    lines.Count(x =>
                        x.Contains(
                            $"has another DEFAULT for \"{column}\"",
                            StringComparison.Ordinal
                        )
                    )
                )
                .IsEqualTo(1);
        }
    }

    // SQLite stores what it cannot turn into the type of the column as it is.
    [Test]
    [Arguments("Bool @default(false)", "'true'")]
    [Arguments("Int @default(0)", "'abc'")]
    [Arguments("Int @default(3)", "3.7")]
    public async Task Sqlite_says_a_default_that_a_cast_would_make_the_same(
        string member,
        string other
    )
    {
        var schema = $$"""
            create module app
            create entity Note { id: Int @primary; value: {{member}} }
            """;

        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            $"CREATE TABLE \"app.note\" (id INTEGER NOT NULL PRIMARY KEY, value INTEGER NOT NULL DEFAULT {other})"
        );

        await BaselineAsync(database, schema);

        await Assert
            .That((await StatusAsync(database, schema)).Divergences.Single().Message)
            .Contains($"another DEFAULT for \"value\": {other}");
    }

    [Test]
    public async Task Sqlite_asks_for_no_default_of_a_key_that_is_the_number_of_the_row()
    {
        const string schema = """
            create module app
            create function next(): Int = postgres::"app.next", sqlite::"random"
            create entity Note { id: Int @primary @default(next()); what: String }
            """;

        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE TABLE \"app.note\" (id INTEGER NOT NULL PRIMARY KEY, what TEXT NOT NULL)"
        );

        await BaselineAsync(database, schema);

        await Assert
            .That((await StatusAsync(database, schema)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // The role searches its schema first, so user functions shadow now() and transaction_timestamp().
    [Test]
    public async Task PostgreSql_computes_nothing_where_a_schema_is_searched_before_the_built_in_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);

        var role = "goodb_sp_" + Guid.NewGuid().ToString("N")[..8];

        await database.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            ALTER ROLE "{role}" SET search_path = app, pg_catalog;
            CREATE SEQUENCE app.ran;
            CREATE FUNCTION app.now() RETURNS timestamptz LANGUAGE sql
              AS $$ SELECT pg_catalog.now() FROM nextval('app.ran') $$;
            CREATE FUNCTION app.transaction_timestamp() RETURNS timestamptz LANGUAGE sql
              AS $$ SELECT pg_catalog.now() FROM nextval('app.ran') $$;
            GRANT USAGE ON SCHEMA goodb, app TO "{role}";
            GRANT SELECT ON goodb.migration_history TO "{role}";
            GRANT SELECT ON app.note TO "{role}";
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var dataSource = GoodbPostgres.CreateDataSource(connection.ConnectionString);

        var reader = new MigrationStatusReader(
            Directory(Notes).Directory,
            PostgreSqlMigrationDatabase.Instance
        );

        foreach (var name in new[] { "app.now()", "app.transaction_timestamp()" })
        {
            await database.ExecuteAsync(
                $"ALTER TABLE app.note ALTER COLUMN created_at SET DEFAULT {name}"
            );

            var diverged = await reader.ReadAsync(dataSource, project: null);

            await Assert
                .That(diverged.Divergences.Single().Message)
                .Contains($"another DEFAULT for \"created_at\": {name}");

            await Assert
                .That(await database.RowsAsync("SELECT is_called::text FROM app.ran"))
                .IsEquivalentTo(["false"]);
        }

        foreach (var name in new[] { "pg_catalog.transaction_timestamp()", "pg_catalog.now()" })
        {
            await database.ExecuteAsync(
                $"ALTER TABLE app.note ALTER COLUMN created_at SET DEFAULT {name}"
            );

            var current = await reader.ReadAsync(dataSource, project: null);

            await Assert.That(current.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(current.Warnings).IsEmpty();

            await Assert
                .That(await database.RowsAsync("SELECT is_called::text FROM app.ran"))
                .IsEquivalentTo(["false"]);
        }
    }

    [Test]
    public async Task PostgreSql_says_what_to_do_with_a_column_that_numbers_itself()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notes);

        await database.ExecuteAsync(
            "ALTER TABLE app.note ALTER COLUMN size DROP DEFAULT, ALTER COLUMN size ADD GENERATED BY DEFAULT AS IDENTITY"
        );

        await Assert
            .That(await OnlyDifferenceAsync(database, Notes))
            .Contains("gives \"size\" a value of its own")
            .And.Contains("Declare the member '@generated'")
            .And.Contains("take the identity or the expression away from the column");
    }

    // The table is not one of the migrations: it is said, and nothing is Diverged. 'ORM436' only asks for some default.
    [Test]
    public async Task PostgreSql_warns_of_another_default_on_the_table_of_an_external_entity()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.tags (id integer PRIMARY KEY, kind text NOT NULL DEFAULT 'other', mood text DEFAULT 'calm')"
        );

        var applied = await ApplyAsync(database, Tags);
        var status = await StatusAsync(database, Tags);

        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That(applied.Notes.Single()).Contains(OtherDefaultOfKind);
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings.Single()).Contains(OtherDefaultOfKind);

        await database.ExecuteAsync("ALTER TABLE app.tags ALTER COLUMN kind SET DEFAULT 'plain'");

        await Assert.That((await StatusAsync(database, Tags)).Warnings).IsEmpty();
    }

    [Test]
    public async Task Sqlite_warns_of_another_default_on_the_table_of_an_external_entity()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE TABLE \"tags\" (id INTEGER NOT NULL PRIMARY KEY, kind TEXT NOT NULL DEFAULT 'other', mood TEXT DEFAULT 'calm')"
        );

        var applied = await database.ApplyAsync(SqliteDirectory(Tags));
        var status = await StatusAsync(database, Tags);

        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That(applied.Notes.Single()).Contains(OtherDefaultOfKind);
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings.Single()).Contains(OtherDefaultOfKind);
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts)
        );

    private static async Task<SqliteAppliedDatabase> AdoptedSqliteAsync(string columns)
    {
        var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            $"CREATE TABLE \"app.note\" (id INTEGER NOT NULL PRIMARY KEY, version INTEGER NOT NULL, {columns})"
        );

        await BaselineAsync(database, Notes);

        return database;
    }

    private static async Task BaselineAsync(AppliedDatabase database)
    {
        var report = await new MigrationRecorder(
            Directory(Notes),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task BaselineAsync(SqliteAppliedDatabase database, string schema)
    {
        var report = await new MigrationRecorder(
            SqliteDirectory(schema),
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task<string> OnlyDifferenceAsync(AppliedDatabase database, string schema)
    {
        var status = await StatusAsync(database, schema);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var message = status.Divergences.Single().Message;

        await Assert.That(message).DoesNotContain("\n");

        return message;
    }

    private static async Task ExpectUpToDate(BothAsync databases, params string[] texts)
    {
        foreach (
            var status in new[]
            {
                await StatusAsync(databases.PostgreSql, texts),
                await StatusAsync(databases.Sqlite, texts),
            }
        )
        {
            await Assert.That(status.Divergences.Select(x => x.Message)).IsEmpty();
            await Assert.That(status.Warnings).IsEmpty();
        }
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            Directory(texts).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

    private static async Task<MigrationStatus> StatusAsync(
        SqliteAppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            SqliteDirectory(texts).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
}
