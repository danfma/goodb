using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 063: <c>adopt @index(…)</c> takes an index that the database has, and runs nothing.</summary>
public sealed class AdoptedIndexConformanceTests
{
    private const string Created =
        "create module shop; create entity Sale { id: Int @primary; at: Int; code: String; deleted: Int; "
        + "tags: List<String> }";

    private const string Adopted = """
        alter entity Sale {
          adopt index(at desc, code)
          adopt unique(code, where: deleted == 0, name: "live_code")
          adopt postgres::index(tags, using: "gin")
        }
        """;

    private const string ByHand =
        "CREATE INDEX sale_at_code_idx ON shop.sale (at DESC, code); "
        + "CREATE UNIQUE INDEX live_code ON shop.sale (code) WHERE (deleted = 0); "
        + "CREATE INDEX sale_tags_idx ON shop.sale USING gin (tags)";

    private const string SqliteByHand =
        "CREATE INDEX \"shop.sale_at_code_idx\" ON \"shop.sale\" (at DESC, code); "
        + "CREATE UNIQUE INDEX live_code ON \"shop.sale\" (code) WHERE deleted = 0";

    private const string Added = "alter entity Sale { add index(code, name: \"by_code\") }";

    private const string WithAdoption =
        "alter entity Sale { add note: String?; adopt index(at, name: \"by_at\") }";

    private const string Notices =
        "create module app; create entity Notice { id: Int @primary; tenant_id: Int; state: String }";

    private const string AdoptedOpen =
        "module app; alter entity Notice { add note: String?; "
        + "adopt unique(tenant_id, where: state == \"Open\", name: \"ux_open\") }";

    private const string NoticesWithIndex =
        "create module app; create entity Notice { id: Int @primary; tenant_id: Int; state: String; "
        + "rules { unique(tenant_id, where: state == \"Open\", name: \"ux_open\") } }";

    private const string Seen = "module app; alter entity Notice { add seen: Int? }";

    private const string EndTheRun =
        "SELECT pg_terminate_backend(pid, 10000) FROM pg_locks WHERE locktype = 'advisory' AND granted "
        + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    [Test]
    public async Task PostgreSql_records_the_indexes_that_it_has()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);
        await database.ExecuteAsync(ByHand);

        var report = await ApplyAsync(database, Created, Adopted);
        var status = await IndexDrift.StatusAsync(database, Created, Adopted);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied).Contains("0002_m2");
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);

        await Assert
            .That(
                (
                    await database.RowsAsync(
                        "SELECT sql FROM goodb.migration_history WHERE position = 2"
                    )
                ).Single()
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Sqlite_records_the_indexes_that_it_has()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Created);
        await database.ExecuteAsync(SqliteByHand);

        await database.AppliesAsync(Created, Adopted);

        var status = await IndexDrift.StatusAsync(database, Created, Adopted);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That((await database.RecordedSqlAsync())[1]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task PostgreSql_refuses_before_anything_runs_what_it_does_not_have_as_said()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        var missing = await ApplyAsync(database, Created, WithAdoption);
        await database.ExecuteAsync("CREATE UNIQUE INDEX by_at ON shop.sale (code)");
        var other = await ApplyAsync(database, Created, WithAdoption);

        await Assert.That(missing.Refusal?.Code).IsEqualTo("ORM575");

        await Assert
            .That(missing.Refusal?.Message)
            .Contains(
                "0002_m2.goml(1): \"shop\".\"sale\" does not have the index \"by_at\": there is no such index."
            );

        await Assert
            .That(other.Refusal?.Message)
            .Contains(
                "it is unique, and the declared one is not; its key is (code), and not (at)."
            );

        await Assert
            .That(
                (
                    await database.RowsAsync(
                        "SELECT count(*) FROM information_schema.columns WHERE table_name = 'sale' "
                            + "AND column_name = 'note'"
                    )
                ).Single()
            )
            .IsEqualTo("0");

        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(1);
    }

    [Test]
    public async Task Sqlite_refuses_before_anything_runs_what_it_does_not_have_as_said()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Created);
        var before = await database.EverythingAsync();

        var missing = await database.ApplyAsync(Created, WithAdoption);

        await Assert.That(missing.Refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(missing.Refusal?.Message).Contains("there is no such index");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        await database.ExecuteAsync("CREATE INDEX by_at ON \"shop.sale\" (code)");

        await Assert
            .That((await database.ApplyAsync(Created, WithAdoption)).Refusal?.Message)
            .Contains("its key is (code), and not (at)");
    }

    [Test]
    public async Task A_unique_index_that_is_adopted_is_told_of_its_collations_and_not_of_its_condition()
    {
        var directory = Directory(Created, Adopted);

        var migration = directory.Sequence.Migrations[1];
        var notes = string.Join('\n', migration.Notes);

        await Assert.That(notes).DoesNotContain("the condition of the adopted index");

        // 'script' looks at no database, so it goes on saying that nothing compared it.
        await Assert
            .That(string.Join('\n', migration.ScriptNotes))
            .Contains("the condition of the adopted index \"live_code\" is not compared")
            .And.Contains(
                "the calls and the collations in the key of the adopted index \"live_code\" are not compared"
            );

        await Assert
            .That(notes)
            .Contains(
                "the operator classes of the adopted unique index \"live_code\" are not compared"
            );
    }

    [Test]
    public async Task A_plain_index_that_is_adopted_is_told_by_script_of_its_collations()
    {
        var directory = Directory(Created, "alter entity Sale { adopt index(at) }");

        await Assert
            .That(string.Join('\n', directory.Sequence.Migrations[1].ScriptNotes))
            .Contains(
                "the calls and the collations in the key of the adopted index \"sale_at_idx\" are not compared"
            );
    }

    [Test]
    public async Task The_error_of_an_index_that_is_there_says_that_adopt_exists()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, Created);
        await sqlite.AppliesAsync(Created);
        await database.ExecuteAsync("CREATE INDEX by_code ON shop.sale (code)");
        await sqlite.ExecuteAsync("CREATE INDEX by_code ON \"shop.sale\" (code)");

        var refused = await ApplyAsync(database, Created, Added);
        var sqliteRefused = await sqlite.ApplyAsync(Created, Added);

        await Assert.That(refused.Refusal?.Message).Contains("42P07");
        await Assert.That(refused.Refusal?.Message).Contains("'adopt' in place of 'add'");
        await Assert.That(sqliteRefused.Refusal?.Message).Contains("'adopt' in place of 'add'");
    }

    [Test]
    public async Task Declare_takes_no_adopted_index()
    {
        var directory = Directory(
            Created,
            "declare { alter entity Sale { adopt index(at) } } run { sql { SELECT 1; } }"
        );

        await Assert
            .That(directory.Sequence.Migrations[1].Unwritable?.Message)
            .Contains("'declare' looks for no index");
    }

    // 063 + 078: adopting a partial index whose condition uses '??' works on both databases.
    [Test]
    public async Task An_index_whose_condition_uses_coalesce_is_adopted_on_both_databases()
    {
        const string created =
            "create module shop; create entity Sale { id: Int @primary; code: String; level: Int?; fallback: Int? }";

        const string adopted =
            "module shop; alter entity Sale { adopt unique(code, where: (level ?? fallback ?? 0) > 0, name: \"live_level\") }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, created);
        await sqlite.AppliesAsync(created);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX live_level ON shop.sale (code) WHERE (COALESCE(level, COALESCE(fallback, 0)) > 0)"
        );

        await sqlite.ExecuteAsync(
            "CREATE UNIQUE INDEX live_level ON \"shop.sale\" (code) WHERE (COALESCE(level, COALESCE(fallback, 0))) > 0"
        );

        var pgReport = await ApplyAsync(database, created, adopted);
        var sqReport = await sqlite.ApplyAsync(created, adopted);
        var pgStatus = await IndexDrift.StatusAsync(database, created, adopted);
        var sqStatus = await IndexDrift.StatusAsync(sqlite, created, adopted);

        await Assert.That(pgReport.Refusal?.Message).IsNull();
        await Assert.That(sqReport.Refusal?.Message).IsNull();
        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task PostgreSql_refuses_an_index_whose_condition_is_another_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notices);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE state = 'closed'"
        );

        var report = await ApplyAsync(database, Notices, AdoptedOpen);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM575");

        await Assert
            .That(report.Refusal?.Message)
            .Contains(
                "0002_m2.goml(1): \"app\".\"notice\" does not have the index \"ux_open\": its condition is "
                    + "(state = 'closed'::text), and the declared one is (state = 'Open'::text)."
            );

        await Assert.That(report.Refusal?.Message).Contains("language: \"sql\"");

        await Assert.That(await ColumnsOfNoteAsync(database)).IsEqualTo("0");
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(1);
    }

    [Test]
    public async Task Sqlite_refuses_an_index_whose_condition_is_another_one()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Notices);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX ux_open ON \"app.notice\" (tenant_id) WHERE state = 'closed'"
        );

        var before = await database.EverythingAsync();

        var report = await database.ApplyAsync(Notices, AdoptedOpen);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM575");

        await Assert
            .That(report.Refusal?.Message)
            .Contains("its condition is state = 'closed', and the declared one is");

        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    [Arguments(
        "String",
        "state == \"a\" || state == \"b\"",
        "state = 'a'::text OR (state)::text = 'b'"
    )]
    [Arguments("String", "state in [\"a\", \"b\"]", "state IN ('a', 'b')")]
    [Arguments("String", "state in [\"a\", \"b\"]", "state = ANY (ARRAY['a', 'b'])")]
    [Arguments("String(20)", "state == \"a\"", "(state)::text = 'a'::text")]
    [Arguments("String(20)", "state in [\"a\", \"b\"]", "state IN ('a', 'b')")]
    // What PostgreSQL has of the one before once its dump is restored.
    [Arguments(
        "String(20)",
        "state in [\"a\", \"b\"]",
        "(state)::text = ANY (ARRAY[('a'::character varying)::text, ('b'::character varying)::text])"
    )]
    public async Task PostgreSql_adopts_the_same_condition_written_in_another_way(
        string type,
        string declared,
        string written
    )
    {
        var created =
            $"create module app; create entity Notice {{ id: Int @primary; tenant_id: Int; state: {type} }}";

        var adopted =
            $"module app; alter entity Notice {{ adopt unique(tenant_id, where: {declared}, name: \"ux_open\") }}";

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, created);

        await database.ExecuteAsync(
            $"CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE {written}"
        );

        var report = await ApplyAsync(database, created, adopted);
        var status = await IndexDrift.StatusAsync(database, created, adopted);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    public async Task PostgreSql_records_with_a_warning_a_condition_that_it_cannot_compare()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notices);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE state = 'closed'"
        );

        var builder = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        var role = $"goodb_notemp_{Guid.NewGuid():N}"[..28];

        await database.ExecuteAsync(
            $"CREATE ROLE \"{role}\" LOGIN PASSWORD 'secret' NOSUPERUSER; "
                + $"REVOKE TEMP ON DATABASE \"{builder.Database}\" FROM PUBLIC; "
                + $"GRANT CREATE ON DATABASE \"{builder.Database}\" TO \"{role}\"; "
                + $"GRANT USAGE, CREATE ON SCHEMA goodb, app TO \"{role}\"; "
                + $"GRANT SELECT, INSERT ON goodb.migration_history TO \"{role}\"; "
                + $"ALTER TABLE app.notice OWNER TO \"{role}\""
        );

        try
        {
            builder.Username = role;
            builder.Password = "secret";

            await using var roleDataSource = GoodbPostgres.CreateDataSource(
                builder.ConnectionString
            );

            var warnings = new List<string>();

            var report = await new MigrationApplier(
                roleDataSource,
                AppliedDatabase.ToolVersion
            ).ApplyAsync(Directory(Notices, AdoptedOpen), onWarning: warnings.Add);

            await Assert.That(report.Refusal?.Message).IsNull();
            await Assert.That(report.Applied).Contains("0002_m2");

            await Assert
                .That(warnings.Single(x => x.Contains("condition")))
                .Contains(
                    "The condition of index \"ux_open\" on \"app\".\"notice\" was not compared"
                )
                .And.Contains("temporary table");
        }
        finally
        {
            // A role is of the whole server, and outlives the database of the test.
            await database.ExecuteAsync(
                $"REASSIGN OWNED BY \"{role}\" TO CURRENT_USER; DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\""
            );
        }
    }

    [Test]
    public async Task Baseline_says_a_condition_that_is_another_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.notice (id int NOT NULL CONSTRAINT notice_pkey PRIMARY KEY, "
                + "tenant_id int NOT NULL, state text NOT NULL); "
                + "CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE state = 'closed'"
        );

        await sqlite.ExecuteAsync(
            "CREATE TABLE \"app.notice\" (id INTEGER NOT NULL PRIMARY KEY, tenant_id INTEGER NOT NULL, "
                + "state TEXT NOT NULL); "
                + "CREATE UNIQUE INDEX ux_open ON \"app.notice\" (tenant_id) WHERE state = 'closed'"
        );

        var report = await new MigrationRecorder(
            Directory(NoticesWithIndex),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        var sqliteReport = await new MigrationRecorder(
            SqliteDirectory(NoticesWithIndex),
            sqlite.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        foreach (var baseline in new[] { report, sqliteReport })
        {
            await Assert.That(baseline.Refusal?.Message).IsNull();

            await Assert
                .That(baseline.Notes.Single())
                .Contains("The condition of index \"ux_open\"")
                .And.Contains("'closed'")
                .And.Contains("'Open'");
        }
    }

    // The index by hand has an operator class that the method has no default for: the condition is compared all the same.
    [Test]
    public async Task PostgreSql_compares_the_condition_of_an_index_with_an_operator_class_of_its_own()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notices);

        await database.ExecuteAsync(
            "CREATE EXTENSION IF NOT EXISTS pg_trgm SCHEMA public; "
                + "CREATE INDEX by_state ON app.notice USING gin (state public.gin_trgm_ops) "
                + "WHERE state = 'closed'"
        );

        var report = await ApplyAsync(
            database,
            Notices,
            "module app; alter entity Notice { adopt postgres::index(state, using: \"gin\", "
                + "where: state == \"Open\", name: \"by_state\") }"
        );

        await Assert
            .That(report.Refusal?.Message)
            .Contains("its condition is (state = 'closed'::text)");
    }

    // Each kind of difference has its own way out.
    [Test]
    public async Task The_refusal_says_the_way_out_of_each_kind_of_difference()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notices);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE state = 'closed'"
        );

        var report = await ApplyAsync(
            database,
            Notices,
            "module app; alter entity Notice { adopt unique(tenant_id, where: state == \"Open\", "
                + "name: \"ux_open\"); adopt index(state, name: \"by_state\") }"
        );

        await Assert
            .That(report.Refusal?.Message)
            .Contains("'add' in place of 'adopt'")
            .And.Contains("language: \"sql\"")
            .And.Contains("run 'goodb migration lock'");

        await Assert
            .That(report.Refusal!.Message.Split("goodb migration lock").Length)
            .IsEqualTo(2);
    }

    // What was committed is told, though the connection is gone when the session is made clean for the next one.
    [Test]
    public async Task PostgreSql_reports_what_it_applied_when_the_connection_ends_before_an_adoption()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notices);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE state = 'Open'"
        );

        var ended = 0;

        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(
            Directory(Notices, Seen, AdoptedOpen),
            onApplied: (_, _) => ended += EndedBackendsOfTheRun(database)
        );

        await Assert.That(ended).IsEqualTo(1);
        await Assert.That(report.Applied).IsEquivalentTo(["0002_m2"]);
        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM251");

        await Assert
            .That(report.Refusal?.Message)
            .Contains("0003_m3 was not applied")
            .And.Contains("Applied before it: 0002_m2.");

        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(2);
    }

    // Asked from a connection of its own, and at once: the run goes on as soon as the callback returns.
    private static int EndedBackendsOfTheRun(AppliedDatabase database)
    {
        using var connection = new NpgsqlConnection(database.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(EndTheRun, connection);
        using var reader = command.ExecuteReader();
        var ended = 0;

        while (reader.Read())
        {
            ended += reader.GetBoolean(0) ? 1 : 0;
        }

        return ended;
    }

    // What a migration leaves set in the session of the run does not decide what is compared for the next one.
    [Test]
    public async Task PostgreSql_compares_the_condition_whatever_the_migration_before_left_set()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Notices);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX ux_open ON app.notice (tenant_id) WHERE state = 'closed'"
        );

        var report = await ApplyAsync(
            database,
            Notices,
            "sql { SET default_transaction_read_only = on; }",
            AdoptedOpen
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM575");
    }

    private static async Task<string> ColumnsOfNoteAsync(AppliedDatabase database) =>
        (
            await database.RowsAsync(
                "SELECT count(*) FROM information_schema.columns WHERE table_name = 'notice' "
                    + "AND column_name = 'note'"
            )
        ).Single();

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts)
        );
}
