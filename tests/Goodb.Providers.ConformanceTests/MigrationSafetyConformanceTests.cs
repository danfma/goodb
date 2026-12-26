using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031: a migration runs once, whatever the search path, the role, the session and who runs it.</summary>
public sealed class MigrationSafetyConformanceTests
{
    private const string Doubled = "SELECT a FROM public.amount";

    private const string Sleeping =
        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() "
        + "AND wait_event = 'PgSleep'";

    private const string LockHolder =
        "SELECT pg_terminate_backend(pid) FROM pg_locks WHERE locktype = 'advisory' AND granted "
        + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    // What a migration may leave in its session, as the next one sees it.
    private const string Leftovers =
        "SELECT current_setting('TimeZone') AS zone, current_setting('search_path') AS path, current_user::text "
        + "AS role, session_user::text AS session, (to_regclass('pg_temp.scratch') IS NULL) AS no_temp, "
        + "(SELECT count(*) FROM pg_prepared_statements WHERE from_sql) AS prepared, "
        + "(SELECT count(*) FROM pg_cursors WHERE name = 'held') AS cursors, "
        + "(SELECT count(*) FROM pg_listening_channels()) AS channels";

    [Test]
    public async Task A_role_named_as_a_module_does_not_run_a_migration_twice()
    {
        await using var database = await CreateAsync();
        var (role, asRole) = await RoleAsync(database, "CREATE ON DATABASE");
        await PrepareAmountAsync(database, role);
        PreparedMigration[] migrations =
        [
            Migration(1, "module", new CreateSchema(role)),
            Double(2),
        ];

        for (var i = 0; i < 3; i++)
        {
            var report = await ApplyAsync(asRole, migrations);

            await Assert.That(report.Refusal).IsNull();
        }

        await Assert.That(await database.RowsAsync(Doubled)).IsEquivalentTo(["200"]);
    }

    [Test]
    public async Task A_script_run_by_a_role_named_as_a_module_runs_a_migration_once()
    {
        await using var database = await CreateAsync();
        var (role, _) = await RoleAsync(database, "CREATE ON DATABASE");
        await PrepareAmountAsync(database, role);
        var sequence = MigrationSequence.Of([
            Migration(1, "module", new CreateSchema(role)),
            Double(2),
        ]);

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion)
            .Script!;

        await database.RunWithPsqlAsync(script, role);
        await database.RunWithPsqlAsync(script, role);

        await Assert.That(await database.RowsAsync(Doubled)).IsEquivalentTo(["200"]);
    }

    [Test]
    public async Task A_renamed_schema_of_the_search_path_does_not_take_the_history_with_it()
    {
        await using var database = await CreateAsync();
        await database.ExecuteAsync("CREATE SCHEMA old_name");
        await PrepareAmountAsync(database, "public");
        var onPath = database.ConnectionString + ";Search Path=old_name,public";

        PreparedMigration[] migrations =
        [
            Double(1),
            Migration(2, "rename", new RenameSchema("old_name", "new_name")),
        ];

        await Assert.That((await ApplyAsync(onPath, migrations)).Refusal).IsNull();
        var again = await ApplyAsync(onPath, migrations);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied).IsEmpty();
        await Assert.That(await database.RowsAsync(Doubled)).IsEquivalentTo(["200"]);
    }

    [Test]
    public async Task Losing_the_session_that_holds_the_lock_loses_the_run()
    {
        await using var database = await CreateAsync();
        await database.ExecuteAsync("CREATE TABLE public.log (n int)");

        var slow = Prepared(
            1,
            "slow",
            "slow",
            withoutTransaction: true,
            Sql("INSERT INTO public.log SELECT 1 FROM pg_sleep(3)")
        );

        var first = Task.Run(() => database.ApplyAsync(slow));
        await database.WaitUntilAsync(Sleeping);
        await database.ExecuteAsync(LockHolder);
        var second = await database.ApplyAsync(slow);
        var report = await first;

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(second.Refusal).IsNull();
        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM public.log"))
            .IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task A_migration_that_gives_up_the_lock_stops_the_run_before_the_next()
    {
        await using var database = await CreateAsync();
        await database.ExecuteAsync("CREATE TABLE public.log (n int)");

        var report = await database.ApplyAsync(
            Migration(1, "unlock", Sql("SELECT pg_advisory_unlock_all()")),
            Migration(2, "after", Sql("INSERT INTO public.log VALUES (1)"))
        );

        await Assert.That(report.Applied).IsEquivalentTo(["0001_unlock"]);
        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0002_after was not applied");
        await Assert.That(report.Refusal.Message).Contains("lock");
        await Assert.That(report.Refusal.Message).Contains("connection pooler in transaction mode");
        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM public.log"))
            .IsEquivalentTo(["0"]);
    }

    [Test]
    public async Task Apply_runs_with_a_pool_of_one_connection()
    {
        await using var database = await CreateAsync();

        var report = await ApplyAsync(
            database.ConnectionString + ";Maximum Pool Size=1;Timeout=5",
            Initial(),
            Prepared(2, "one", "one", withoutTransaction: true, Sql("SELECT 1"))
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Each_migration_of_an_apply_begins_as_a_session_of_its_own(
        bool withoutTransaction
    )
    {
        await using var database = await CreateAsync();
        var migrations = await DirtyingAsync(database, withoutTransaction);

        var report = await database.ApplyAsync(migrations);

        await Assert.That(report.Refusal).IsNull();
        await AssertCleanAsync(database);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Each_block_of_a_script_begins_as_a_session_of_its_own(bool withoutTransaction)
    {
        await using var database = await CreateAsync();
        var migrations = await DirtyingAsync(database, withoutTransaction);

        var script = MigrationScript
            .Write(
                PostgreSqlMigrationDatabase.Instance,
                MigrationSequence.Of(migrations),
                ToolVersion
            )
            .Script!;

        var errors = await database.RunWithPsqlAsync(script);

        await Assert.That(errors).IsEqualTo(string.Empty);
        await AssertCleanAsync(database);
    }

    [Test]
    public async Task A_role_that_cannot_create_applies_where_the_history_is()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        var (role, asRole) = await RoleAsync(database, privilege: null);
        await GrantHistoryAsync(database, role);
        await database.ExecuteAsync(
            $"GRANT USAGE ON SCHEMA app TO {role}; GRANT INSERT ON app.owner TO {role}"
        );

        var report = await ApplyAsync(
            asRole,
            first,
            Migration(2, "insert", Sql("INSERT INTO app.owner VALUES (1)"))
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied).IsEquivalentTo(["0002_insert"]);
    }

    // 'public' is there already: no statement asks for the right to create it.
    [Test]
    public async Task A_migration_of_public_alone_needs_no_right_to_create_schemas()
    {
        await using var database = await CreateAsync();

        await database.ExecuteAsync("CREATE SCHEMA goodb");

        var (role, asRole) = await RoleAsync(database, privilege: null);

        await database.ExecuteAsync(
            $"GRANT USAGE, CREATE ON SCHEMA public TO {role}; GRANT USAGE, CREATE ON SCHEMA goodb TO {role}"
        );

        await using var dataSource = GoodbPostgres.CreateDataSource(asRole);

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            dataSource,
            ToolVersion
        ).ApplyAsync(
            LanguageMigrations.Directory(
                "create module public; create entity Jotting { id: Int @primary; }"
            )
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(await database.RowsAsync("SELECT to_regclass('public.jotting')::text"))
            .IsEquivalentTo(["jotting"]);
    }

    [Test]
    public async Task A_role_that_cannot_create_runs_a_script_where_the_history_is()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        var (role, _) = await RoleAsync(database, privilege: null);
        await GrantHistoryAsync(database, role);
        await database.ExecuteAsync(
            $"GRANT USAGE ON SCHEMA app TO {role}; GRANT INSERT ON app.owner TO {role}"
        );

        var sequence = MigrationSequence.Of([
            first,
            Migration(2, "insert", Sql("INSERT INTO app.owner VALUES (1)")),
        ]);

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion, from: 2)
            .Script!;

        await Assert.That(await database.RunWithPsqlAsync(script, role)).IsEqualTo(string.Empty);
        await Assert
            .That(await database.RowsAsync("SELECT id FROM app.owner"))
            .IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task An_older_history_with_rows_in_any_schema_is_refused_by_apply_and_script()
    {
        await using var database = await CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA elsewhere; CREATE TABLE elsewhere.goodb_migration_history (name text); "
                + "INSERT INTO elsewhere.goodb_migration_history VALUES ('create')"
        );

        var report = await database.ApplyAsync(Initial());

        var script = MigrationScript
            .Write(
                PostgreSqlMigrationDatabase.Instance,
                MigrationSequence.Of([Initial()]),
                ToolVersion
            )
            .Script!;

        var errors = await database.RunWithPsqlAsync(script);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM246");
        await Assert.That(report.Refusal.Message).Contains("\"elsewhere\".goodb_migration_history");
        await Assert.That(errors).Contains("ORM246 elsewhere.goodb_migration_history");

        await Assert
            .That(
                await database.RowsAsync("SELECT count(*) FROM pg_tables WHERE schemaname = 'app'")
            )
            .IsEquivalentTo(["0"]);
    }

    [Test]
    public async Task An_older_history_without_rows_is_left_alone()
    {
        await using var database = await CreateAsync();
        await database.ExecuteAsync("CREATE TABLE public.goodb_migration_history (name text)");

        var report = await database.ApplyAsync(Initial());

        await Assert.That(report.Refusal).IsNull();
    }

    [Test]
    public async Task A_module_in_the_schema_of_the_history_is_refused_before_anything_runs()
    {
        await using var database = await CreateAsync();

        PreparedMigration[] migrations =
        [
            Initial(),
            Migration(2, "clash", new CreateSchema("goodb")),
        ];

        var report = await database.ApplyAsync(migrations);

        var script = MigrationScript.Write(
            PostgreSqlMigrationDatabase.Instance,
            MigrationSequence.Of(migrations),
            ToolVersion
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM236");
        await Assert.That(report.Refusal.Message).Contains("0002_clash.goml(2)");
        await Assert.That(script.Refusal!.Code).IsEqualTo("ORM236");
        await Assert.That(report.Applied).IsEmpty();
    }

    [Test]
    public async Task Two_applications_in_one_database_give_their_histories_two_schemas()
    {
        await using var database = await CreateAsync();
        var other = HistorySchema.From("Other \"history\"");
        await database.ApplyAsync(Initial());
        var migration = Migration(1, "create", Sql("SELECT 1"));

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            ToolVersion,
            other
        ).ApplyAsync(HandMadeMigrations.Of([migration]));

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied).IsEquivalentTo(["0001_create"]);

        var script = MigrationScript
            .Write(
                PostgreSqlMigrationDatabase.Instance,
                MigrationSequence.Of([migration]),
                ToolVersion,
                historySchema: other
            )
            .Script!;

        await Assert.That(await database.RunWithPsqlAsync(script)).Contains("duplicate key value");
    }

    // The index waits for the transactions that hold a snapshot, so a script that waited in one statement would end
    // neither.
    [Test]
    public async Task A_script_waits_for_an_apply_that_builds_an_index_beside_writers()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var index = Prepared(
            2,
            "index",
            "index",
            withoutTransaction: true,
            Sql("CREATE INDEX CONCURRENTLY item_a ON app.item (a)")
        );

        var sequence = MigrationSequence.Of([first, index]);

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion, from: 2)
            .Script!;

        await using var writer = await database.DataSource.OpenAsync();
        await writer.BeginAsync();
        await writer.ExecuteAsync(new("INSERT INTO app.item VALUES (1, 1)"));

        var applying = Task.Run(() => database.ApplyAsync(first, index));
        await database.WaitUntilAsync(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() "
                + "AND query LIKE 'CREATE INDEX%' AND wait_event_type = 'Lock'"
        );

        var scripted = Task.Run(() => database.RunWithPsqlAsync(script, stopsAtAnError: true));
        await database.WaitUntilAsync(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() "
                + "AND application_name = 'psql'"
        );

        await writer.CommitAsync();

        await Assert.That((await applying).Refusal).IsNull();
        await Assert.That(await scripted).Contains("index is applied already");

        await Assert
            .That(await database.RecordedAsync())
            .IsEquivalentTo(["create|1|apply", "index|2|apply"]);
    }

    private static PreparedMigration Double(int number) =>
        Migration(number, "double", Sql("UPDATE public.amount SET a = a * 2"));

    private static async Task PrepareAmountAsync(AppliedDatabase database, string role) =>
        await database.ExecuteAsync(
            "CREATE TABLE public.amount (a int); INSERT INTO public.amount VALUES (100); "
                + $"GRANT SELECT, UPDATE ON public.amount TO {role}"
        );

    // A role belongs to the whole server, so each test has one of its own.
    private static async Task<(string Name, string ConnectionString)> RoleAsync(
        AppliedDatabase database,
        string? privilege
    )
    {
        var name = $"role_{Guid.NewGuid():N}";
        var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        await database.ExecuteAsync($"CREATE ROLE {name} LOGIN PASSWORD 'secret'");

        if (privilege is not null)
        {
            await database.ExecuteAsync($"GRANT {privilege} {connection.Database} TO {name}");
        }

        connection.Username = name;
        connection.Password = "secret";

        return (name, connection.ConnectionString);
    }

    private static Task GrantHistoryAsync(AppliedDatabase database, string role) =>
        database.ExecuteAsync(
            $"GRANT USAGE ON SCHEMA goodb TO {role}; "
                + $"GRANT SELECT, INSERT ON goodb.migration_history TO {role}"
        );

    private static async Task<ApplyReport> ApplyAsync(
        string connectionString,
        params PreparedMigration[] migrations
    )
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(connectionString);

        return await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            dataSource,
            ToolVersion
        ).ApplyAsync(HandMadeMigrations.Of(migrations));
    }

    // A migration that leaves in its session all that a session holds, and one that writes down what it finds.
    private static async Task<PreparedMigration[]> DirtyingAsync(
        AppliedDatabase database,
        bool withoutTransaction
    )
    {
        var (role, _) = await RoleAsync(database, privilege: null);

        string[] leaves =
        [
            "SET TIME ZONE 'Asia/Tokyo'",
            "SET search_path TO pg_catalog",
            "CREATE TEMPORARY TABLE scratch (n int)",
            "PREPARE kept AS SELECT 1",
            "DECLARE held CURSOR WITH HOLD FOR SELECT 1",
            "LISTEN news",
            $"SET ROLE {role}",
        ];

        var before = $"CREATE TABLE public.before AS {Leftovers}";
        var after = $"CREATE TABLE public.after AS {Leftovers}";

        return
        [
            Migration(1, "before", Sql(before)),
            Prepared(2, "leaves", "leaves", withoutTransaction, [.. leaves.Select(x => Sql(x))]),
            Migration(3, "after", Sql(after)),
        ];
    }

    private static async Task AssertCleanAsync(AppliedDatabase database)
    {
        var before = await database.RowsAsync("SELECT * FROM public.before");

        await Assert
            .That(await database.RowsAsync("SELECT * FROM public.after"))
            .IsEquivalentTo(before);
        await Assert.That(await database.RecordedAsync()).Count().IsEqualTo(3);
    }
}
