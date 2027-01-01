using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Issue #430: where a unique index keeps what the schema declares as a <c>unique</c>, <c>ORM645</c> gives the statement
/// that makes it the constraint, and says what holds the name where the statement cannot have it.
/// </summary>
public sealed class UniqueOverIndexConformanceTests
{
    private const string Schema = """
        create module app
        create entity Record {
          id: String @primary
          a: String
          b: String
          c: String?
          rules { unique(a, b, name: "ux_records_dedup") }
        }
        """;

    private const string Table = """
        CREATE SCHEMA app;
        CREATE TABLE app.record (
          id text CONSTRAINT record_pkey PRIMARY KEY, a text NOT NULL, b text NOT NULL, c text
        );
        """;

    private const string UsingIndex = "UNIQUE USING INDEX";

    [Test]
    public async Task PostgreSql_makes_the_index_of_the_declared_name_the_constraint()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"{Table} CREATE UNIQUE INDEX ux_records_dedup ON app.record (a, b);"
        );

        var notes = await BaselineAsync(database, Schema);
        var message = await MissingAsync(database, Schema);

        await Assert
            .That(message)
            .Contains(
                "Run: ALTER TABLE \"app\".\"record\" ADD CONSTRAINT \"ux_records_dedup\" UNIQUE USING INDEX \"ux_records_dedup\";"
            )
            .And.DoesNotContain("is taken")
            .And.DoesNotContain("gives it the name");

        await Assert.That(notes.Single()).IsEqualTo(message);

        await AssertRepairedByAsync(database, Schema, message);
    }

    // The oldest and the newest: the catalog of 14 has no 'indnullsnotdistinct', and that of 18 a constraint for each NOT NULL.
    [Test]
    [Arguments("postgres:14-alpine")]
    [Arguments("postgres:18-alpine")]
    public async Task PostgreSql_of_other_versions_makes_the_index_the_constraint(string image)
    {
        await using var server = new PostgreSqlBuilder(image).Build();
        await server.StartAsync();

        await using var dataSource = GoodbPostgres.CreateDataSource(server.GetConnectionString());

        await server.ExecScriptAsync(
            $"{Table} CREATE UNIQUE INDEX ux_records_dedup ON app.record (a, b);"
        );

        var recorder = new MigrationRecorder(
            Directory(Schema),
            dataSource,
            AppliedDatabase.ToolVersion
        );

        var note = (await recorder.BaselineAsync()).Notes.Single();

        await Assert.That(note).Contains("UNIQUE USING INDEX \"ux_records_dedup\";");

        var repair = await server.ExecScriptAsync(StatementOf(note));

        await Assert.That(repair.ExitCode).IsEqualTo(0).Because(repair.Stderr);

        var status = await new MigrationStatusReader(
            Directory(Schema).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(dataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task PostgreSql_says_that_an_index_of_another_name_gets_the_declared_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"{Table} CREATE UNIQUE INDEX \"By Hand\" ON app.record (a, b) WITH (fillfactor = 50);"
        );

        await BaselineAsync(database, Schema);

        var message = await MissingAsync(database, Schema);

        await Assert
            .That(message)
            .Contains("UNIQUE USING INDEX \"By Hand\";")
            .And.Contains("gives it the name \"ux_records_dedup\"");

        await AssertRepairedByAsync(database, Schema, message);

        var indexes = await database.RowsAsync(
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'app' ORDER BY 1"
        );

        await Assert.That(indexes).IsEquivalentTo(["record_pkey", "ux_records_dedup"]);
    }

    [Test]
    [Arguments("UNIQUE INDEX {0} ON app.record (a, b) WHERE c IS NULL", "it has a condition", true)]
    [Arguments("UNIQUE INDEX {0} ON app.record (a, lower(b))", "its key is (a, lower(b))", true)]
    [Arguments("UNIQUE INDEX {0} ON app.record (a, b DESC)", "its key is (a, b desc)", true)]
    [Arguments(
        "UNIQUE INDEX {0} ON app.record (a, b NULLS FIRST)",
        "its key is (a, b nulls first)",
        true
    )]
    [Arguments("UNIQUE INDEX {0} ON app.record (a COLLATE \"C\", b)", "the collation \"C\"", true)]
    [Arguments(
        "UNIQUE INDEX {0} ON app.record (a, b text_pattern_ops)",
        "operator class that is not the default",
        true
    )]
    [Arguments("INDEX {0} ON app.record (a, b)", "it is not unique", true)]
    [Arguments("INDEX {0} ON app.record USING hash (a)", "its method is hash", true)]
    // PostgreSQL makes a constraint of these, which is not the declared one.
    [Arguments("UNIQUE INDEX {0} ON app.record (b, a)", "its key is (b, a)", false)]
    [Arguments("UNIQUE INDEX {0} ON app.record (a, b) INCLUDE (c)", "it includes (c)", false)]
    [Arguments(
        "UNIQUE INDEX {0} ON app.record (a, b) NULLS NOT DISTINCT",
        "it is NULLS NOT DISTINCT",
        false
    )]
    public async Task PostgreSql_does_not_suggest_an_index_that_does_not_serve(
        string index,
        string reason,
        bool isRefusedByPostgreSql
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"{Table} CREATE {index.Replace("{0}", "ux_records_dedup", StringComparison.Ordinal)};"
        );

        await BaselineAsync(database, Schema);

        if (isRefusedByPostgreSql)
        {
            await Assert
                .That(async () =>
                    await database.ExecuteAsync(
                        "ALTER TABLE app.record ADD CONSTRAINT ux_records_dedup UNIQUE USING INDEX ux_records_dedup"
                    )
                )
                .Throws<PostgresException>();
        }

        await AssertNameIsTakenAsync(
            database,
            Schema,
            reason,
            "ALTER INDEX app.ux_records_dedup RENAME TO by_hand"
        );
    }

    [Test]
    public async Task PostgreSql_does_not_suggest_an_index_whose_build_failed()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(Table);

        await database.ExecuteAsync(
            "INSERT INTO app.record VALUES ('1', 'x', 'y'), ('2', 'x', 'y')"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "CREATE UNIQUE INDEX CONCURRENTLY ux_records_dedup ON app.record (a, b)"
                )
            )
            .Throws<PostgresException>();

        await database.ExecuteAsync("DELETE FROM app.record WHERE id = '2'");
        await BaselineAsync(database, Schema);

        await AssertNameIsTakenAsync(
            database,
            Schema,
            "it is not valid",
            "DROP INDEX app.ux_records_dedup"
        );
    }

    [Test]
    [Arguments(
        "CREATE TABLE app.other (a text); CREATE UNIQUE INDEX ux_records_dedup ON app.other (a)",
        "an index of \"app\".\"other\"",
        "DROP INDEX app.ux_records_dedup"
    )]
    [Arguments(
        "ALTER TABLE app.record ADD CONSTRAINT ux_records_dedup EXCLUDE (a WITH =)",
        "it is that of the constraint \"ux_records_dedup\"",
        "ALTER TABLE app.record DROP CONSTRAINT ux_records_dedup"
    )]
    [Arguments(
        "CREATE VIEW app.ux_records_dedup AS SELECT 1 AS one",
        "which is no index",
        "DROP VIEW app.ux_records_dedup"
    )]
    public async Task PostgreSql_says_what_else_holds_the_name(
        string sql,
        string holder,
        string freeing
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync($"{Table} {sql};");
        await BaselineAsync(database, Schema);

        await AssertNameIsTakenAsync(database, Schema, holder, freeing);
    }

    // These have a name among the constraints of the table alone, which refuses both statements too. What PostgreSQL says of
    // 'USING INDEX' is that of the unique index of its own catalog.
    [Test]
    [Arguments("CHECK (a <> '')", "a check of this table", false, "42710")]
    [Arguments("CHECK (a <> '')", "a check of this table", true, "23505")]
    [Arguments(
        "FOREIGN KEY (c) REFERENCES app.record (id)",
        "a foreign key of this table",
        false,
        "42710"
    )]
    public async Task PostgreSql_says_that_another_constraint_of_the_table_holds_the_name(
        string constraint,
        string holder,
        bool hasIndex,
        string sqlState
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"{Table} ALTER TABLE app.record ADD CONSTRAINT ux_records_dedup {constraint};"
        );

        if (hasIndex)
        {
            await database.ExecuteAsync("CREATE UNIQUE INDEX by_hand ON app.record (a, b)");
        }

        await BaselineAsync(database, Schema);

        await AssertNameIsTakenAsync(
            database,
            Schema,
            holder,
            "ALTER TABLE app.record DROP CONSTRAINT ux_records_dedup",
            servesAnother: hasIndex,
            sqlState: sqlState
        );
    }

    // The index that serves cannot get the name either.
    [Test]
    public async Task PostgreSql_says_that_the_name_is_taken_where_an_index_of_another_name_serves()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"""
            {Table}
            CREATE UNIQUE INDEX by_hand ON app.record (a, b);
            CREATE UNIQUE INDEX ux_records_dedup ON app.record (b);
            """
        );

        await BaselineAsync(database, Schema);

        var message = await MissingAsync(database, Schema);

        await Assert.That(message).Contains("UNIQUE USING INDEX \"by_hand\";");

        await AssertNameIsTakenAsync(
            database,
            Schema,
            "its key is (b)",
            "DROP INDEX app.ux_records_dedup",
            servesAnother: true
        );
    }

    [Test]
    public async Task PostgreSql_does_not_suggest_an_index_of_another_name_that_does_not_serve()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"{Table} CREATE UNIQUE INDEX by_hand ON app.record (a, b) WHERE c IS NULL;"
        );

        await BaselineAsync(database, Schema);

        var message = await MissingAsync(database, Schema);

        await Assert
            .That(message)
            .IsEqualTo(
                "\"app\".\"record\" has no unique constraint over \"a\", \"b\" (declared as \"ux_records_dedup\"). "
                    + "Run: ALTER TABLE \"app\".\"record\" ADD CONSTRAINT \"ux_records_dedup\" UNIQUE (\"a\", \"b\");"
            );

        await AssertRepairedByAsync(database, Schema, message);
    }

    // One of the table that is there is dropped by the same statement, so its name is free by then.
    [Test]
    [Arguments("ux_records_dedup UNIQUE (b)")]
    [Arguments("ux_records_dedup UNIQUE (a, b) DEFERRABLE")]
    [Arguments("by_hand UNIQUE (a, b) DEFERRABLE")]
    public async Task PostgreSql_drops_the_other_constraint_and_takes_the_index(string constraint)
    {
        var index = constraint.StartsWith("by_hand", StringComparison.Ordinal)
            ? "ux_records_dedup"
            : "of_the_index";

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"""
            {Table}
            ALTER TABLE app.record ADD CONSTRAINT {constraint};
            CREATE UNIQUE INDEX {index} ON app.record (a, b);
            """
        );

        await BaselineAsync(database, Schema);

        var message = await MissingAsync(database, Schema);

        await Assert
            .That(message)
            .Contains("DROP CONSTRAINT")
            .And.Contains($"UNIQUE USING INDEX \"{index}\";")
            .And.DoesNotContain("is taken");

        await AssertRepairedByAsync(database, Schema, message);
    }

    [Test]
    public async Task PostgreSql_does_not_suggest_the_index_of_a_partitioned_table_or_of_its_partition()
    {
        const string schema = """
            create module app
            create entity Whole {
              a: Int @primary
              b: Int
              rules { unique(a, b, name: "ux_whole") }
            }
            create entity Part {
              a: Int @primary
              b: Int
              rules { unique(a, b, name: "ux_part") }
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.whole (a integer PRIMARY KEY, b integer NOT NULL) PARTITION BY RANGE (a);
            CREATE TABLE app.part PARTITION OF app.whole FOR VALUES FROM (0) TO (10);
            CREATE UNIQUE INDEX ux_whole ON app.whole (a, b);
            """
        );

        await BaselineAsync(database, schema);

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "ALTER TABLE app.whole ADD CONSTRAINT ux_whole UNIQUE USING INDEX ux_whole"
                )
            )
            .Throws<PostgresException>()
            .WithMessageContaining("not supported on partitioned tables");

        var messages = await MessagesAsync(database, schema);

        await Assert.That(messages.Count).IsEqualTo(2);
        await Assert.That(messages).DoesNotContain(x => x.Contains(UsingIndex));

        await Assert
            .That(messages.Single(x => x.Contains("\"ux_whole\"")))
            .Contains("is taken")
            .And.Contains("partitioned table");

        await database.ExecuteAsync("DROP INDEX app.ux_whole");

        // The constraint of the whole gives each partition its own.
        await database.ExecuteAsync(StatementOf(messages.Single(x => x.Contains("\"ux_whole\""))));

        await Assert.That(await MessagesAsync(database, schema)).IsEmpty();
    }

    // Each is an index for Goodb, and no constraint.
    [Test]
    public async Task PostgreSql_leaves_a_declared_index_to_what_declares_it()
    {
        const string schema = """
            create module app
            create entity Record {
              id: String @primary
              a: String
              b: String
              c: String?
              rules {
                unique(a, b, where: c is null, name: "ux_open")
                unique(a, c, distinct_nulls: false, name: "ux_same")
                index(a, b, name: "ix_record")
                unique(a, b, name: "ux_records_dedup")
              }
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"""
            {Table}
            CREATE UNIQUE INDEX ux_open ON app.record (a, b) WHERE c IS NULL;
            CREATE UNIQUE INDEX ux_same ON app.record (a, c) NULLS NOT DISTINCT;
            CREATE UNIQUE INDEX ix_record ON app.record (a, b);
            """
        );

        await BaselineAsync(database, schema);

        var status = await StatusAsync(database, schema);

        await Assert
            .That(status.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM574", "ORM645"]);

        // Else 'ix_record' would be renamed, and the declared index would be missing.
        await Assert
            .That(status.Divergences.Single(x => x.Code == "ORM645").Message)
            .DoesNotContain(UsingIndex);
    }

    [Test]
    public async Task Sqlite_takes_a_unique_index_for_the_constraint_and_its_rebuild_works_beside_a_partial_one()
    {
        const string table =
            "CREATE TABLE \"app.record\" (id TEXT NOT NULL PRIMARY KEY, a TEXT NOT NULL, b TEXT NOT NULL, c TEXT);";

        await using var whole = SqliteAppliedDatabase.Create();

        await whole.ExecuteAsync(
            $"{table} CREATE UNIQUE INDEX ux_records_dedup ON \"app.record\" (a, b);"
        );

        await Assert.That(await BaselineAsync(whole)).IsEmpty();

        await using var partial = SqliteAppliedDatabase.Create();

        await partial.ExecuteAsync(
            $"{table} CREATE UNIQUE INDEX ux_records_dedup ON \"app.record\" (a, b) WHERE c IS NULL;"
        );

        var note = (await BaselineAsync(partial)).Single();

        await Assert
            .That(note)
            .Contains("CONSTRAINT \"ux_records_dedup\" UNIQUE (\"a\", \"b\")")
            .And.DoesNotContain(UsingIndex);

        // SQLite keeps the names of constraints apart from those of indexes, so the index may come back.
        await partial.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            BEGIN;
            CREATE TABLE "app.record_new" (
              id TEXT NOT NULL PRIMARY KEY, a TEXT NOT NULL, b TEXT NOT NULL, c TEXT,
              CONSTRAINT "ux_records_dedup" UNIQUE ("a", "b")
            );
            DROP TABLE "app.record";
            ALTER TABLE "app.record_new" RENAME TO "app.record";
            CREATE UNIQUE INDEX ux_records_dedup ON "app.record" (a, b) WHERE c IS NULL;
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        var status = await new MigrationStatusReader(
            SqliteDirectory(Schema).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(partial.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    /// <summary>
    /// The message says what holds the name, its statement fails with that, and works once the name is free.
    /// </summary>
    private static async Task AssertNameIsTakenAsync(
        AppliedDatabase database,
        string schema,
        string holder,
        string freeing,
        bool servesAnother = false,
        string sqlState = "42P07"
    )
    {
        var message = await MissingAsync(database, schema);

        await Assert
            .That(message)
            .Contains("The name \"ux_records_dedup\" is taken by")
            .And.Contains(holder);

        await Assert.That(message.Contains(UsingIndex)).IsEqualTo(servesAnother);

        var refusal = await Assert
            .That(async () => await database.ExecuteAsync(StatementOf(message)))
            .Throws<PostgresException>();

        await Assert.That(refusal!.SqlState).IsEqualTo(sqlState);

        await database.ExecuteAsync(freeing);
        await AssertRepairedByAsync(database, schema, message);
    }

    private static async Task AssertRepairedByAsync(
        AppliedDatabase database,
        string schema,
        string message
    )
    {
        await database.ExecuteAsync(StatementOf(message));

        var resolved = await StatusAsync(database, schema);

        await Assert.That(resolved.Divergences).IsEmpty();
        await Assert.That(resolved.Warnings).IsEmpty();
        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static string StatementOf(string message) =>
        message[(message.IndexOf("Run: ", StringComparison.Ordinal) + "Run: ".Length)..];

    private static async Task<string> MissingAsync(AppliedDatabase database, string schema) =>
        (await MessagesAsync(database, schema)).Single();

    private static async Task<IReadOnlyList<string>> MessagesAsync(
        AppliedDatabase database,
        string schema
    )
    {
        var status = await StatusAsync(database, schema);

        await Assert.That(status.Divergences.All(x => x.Code == "ORM645")).IsTrue();

        // One divergence says all that is missing, each on a line.
        return [.. status.Divergences.SelectMany(x => x.Message.Split('\n'))];
    }

    private static async Task<IReadOnlyList<string>> BaselineAsync(
        AppliedDatabase database,
        string schema
    )
    {
        var report = await new MigrationRecorder(
            Directory(schema),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();

        return report.Notes;
    }

    private static async Task<IReadOnlyList<string>> BaselineAsync(SqliteAppliedDatabase database)
    {
        var report = await new MigrationRecorder(
            SqliteDirectory(Schema),
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();

        return report.Notes;
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        string schema
    ) =>
        await new MigrationStatusReader(
            Directory(schema).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
}
