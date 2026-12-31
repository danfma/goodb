using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Goodb.Testing.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Proves every runtime migration diagnostic example under <c>docs/diagnostics/examples/</c>
/// (<c>verify: runtime</c>) against real SQLite or PostgreSQL databases via the <c>goodb</c> CLI,
/// verifying both the user-visible diagnostic output and that the documented fix succeeds.
/// </summary>
public sealed partial class RuntimeDiagnosticExamplesUseCases
{
    [Test]
    public async Task Every_runtime_diagnostic_example_is_proved()
    {
        var discovered = RuntimeDiagnosticExampleFile.DiscoverRuntimeIds();

        var proved = typeof(RuntimeDiagnosticExamplesUseCases)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.IsDefined(typeof(TestAttribute), inherit: false))
            .Select(x => DiagnosticMethodPrefix().Match(x.Name))
            .Where(x => x.Success)
            .Select(x => x.Groups[1].Value)
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(discovered).IsEquivalentTo(proved);
    }

    [Test]
    public async Task ORM240_applied_migration_changed()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM240");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));

        solution.Write(
            "migrations/0002_add_email.goml",
            doc.FixFile("migrations/0002_add_email.goml")
        );

        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM241_applied_migration_without_file()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM241");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));

        solution.Write(
            "migrations/0002_add_email.goml",
            doc.FixFile("migrations/0002_add_email.goml")
        );

        await LockAndRequireApplyAsync(solution, database);

        File.Delete(solution.PathOf("migrations", "0002_add_email.goml"));
        File.Delete(solution.PathOf("migrations", "migrations.lock"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write(
            "migrations/0002_add_email.goml",
            doc.FixFile("migrations/0002_add_email.goml")
        );

        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM242_order_does_not_replay()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM242");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_base.goml", doc.ExampleFile("migrations/0001_base.goml"));
        solution.Write("migrations/0002_add_y.goml", doc.ExampleFile("migrations/0003_add_y.goml"));
        await LockAndRequireApplyAsync(solution, database);

        File.Delete(solution.PathOf("migrations", "0002_add_y.goml"));
        File.Delete(solution.PathOf("migrations", "migrations.lock"));

        solution.Write(
            "migrations/0002_free_y.goml",
            doc.ExampleFile("migrations/0002_free_y.goml")
        );

        solution.Write("migrations/0003_add_y.goml", doc.ExampleFile("migrations/0003_add_y.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--allow-destructive",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        // What the message tells to do when the database does not have what 'free_y' does.
        solution.Write("migrations/0002_free_y.goml", doc.FixFile("migrations/0003_free_y.goml"));

        var moved = await solution.GoodbAsync(".", "migration", "rebase", "--move", "free_y");
        await Assert.That(moved.ExitCode).IsEqualTo(0);

        var applied = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--allow-destructive",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(applied.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task ORM243_no_sql_for_database()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM243");
        using var solution = new UserSolution();

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(".", "migration", "script", "--provider", "sqlite");
        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));
        await RequireGoodbAsync(solution, "migration", "lock");
        await RequireGoodbAsync(solution, "migration", "script", "--provider", "sqlite");
    }

    [Test]
    public async Task ORM244_existing_rows_refuse()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM244");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);

        await database.ExecuteAsync(doc.ExampleSql[0]);

        solution.Write(
            "migrations/0002_unique_email.goml",
            doc.ExampleFile("migrations/0002_unique_email.goml")
        );

        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write(
            "migrations/0002_unique_email.goml",
            doc.FixFile("migrations/0002_unique_email.goml")
        );

        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM245_destructive_migration()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM245");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));

        solution.Write(
            "migrations/0002_drop_note.goml",
            doc.ExampleFile("migrations/0002_drop_note.goml")
        );

        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        await RequireGoodbAsync(
            solution,
            "migration",
            "apply",
            "--allow-destructive",
            "--connection",
            database.ConnectionString
        );
    }

    [Test]
    public async Task ORM246_older_migration_history()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM246");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        await database.ExecuteAsync(doc.ExampleSql[0]);
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        await RequireGoodbAsync(
            solution,
            "migration",
            "baseline",
            "--connection",
            database.ConnectionString
        );

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM249_sqlite_would_lose()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM249");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);
        await database.ExecuteAsync(doc.ExampleSql[0]);

        solution.Write(
            "migrations/0002_unique_email.goml",
            doc.ExampleFile("migrations/0002_unique_email.goml")
        );

        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write(
            "migrations/0002_unique_email.goml",
            doc.FixFile("migrations/0002_unique_email.goml")
        );

        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM250_baseline_refused()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM250");
        using var solution = new UserSolution();
        await using var appliedDb = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, appliedDb);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "baseline",
            "--connection",
            appliedDb.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        await using var existingDb = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        await existingDb.ExecuteAsync(doc.FixSql[0]);

        await RequireGoodbAsync(
            solution,
            "migration",
            "baseline",
            "--connection",
            existingDb.ConnectionString
        );
    }

    [Test]
    public async Task ORM251_failed_migration_statement()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM251");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));

        solution.Write(
            "migrations/0002_broken.goml",
            doc.ExampleFile("migrations/0002_broken.goml")
        );

        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0002_broken.goml", doc.FixFile("migrations/0002_broken.goml"));
        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM252_extension_elsewhere()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM252");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        await database.ExecuteAsync(doc.ExampleSql[0]);
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM253_extension_not_allowed()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM253");
        using var solution = new UserSolution();
        var roleName = $"app_user_{Guid.NewGuid():N}";

        try
        {
            await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

            solution.Write(
                "migrations/0001_init.goml",
                doc.ExampleFile("migrations/0001_init.goml")
            );

            await LockAndRequireApplyAsync(solution, database);

            await database.ExecuteAsync(
                $"""
                CREATE ROLE "{roleName}" LOGIN PASSWORD 'secret' NOSUPERUSER NOCREATEDB NOCREATEROLE;
                GRANT USAGE ON SCHEMA goodb TO "{roleName}";
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA goodb TO "{roleName}";
                """
            );

            var plainBuilder = new NpgsqlConnectionStringBuilder(database.ConnectionString)
            {
                Username = roleName,
                Password = "secret",
            };

            var plainConnection = plainBuilder.ConnectionString;

            solution.Write("migrations/0002_ext.goml", doc.ExampleFile("migrations/0002_ext.goml"));
            await RequireGoodbAsync(solution, "migration", "lock");

            var failed = await solution.GoodbAsync(
                ".",
                "migration",
                "apply",
                "--connection",
                plainConnection
            );

            await AssertDiagnosticOutputAsync(failed, doc);

            await database.ExecuteAsync(doc.FixSql[0]);

            await RequireGoodbAsync(
                solution,
                "migration",
                "apply",
                "--connection",
                plainConnection
            );
        }
        finally
        {
            await DropPostgresRoleAsync(roleName);
        }
    }

    [Test]
    public async Task ORM254_extension_not_available()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM254");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    [Arguments(ToolDatabase.Sqlite)]
    [Arguments(ToolDatabase.PostgreSql)]
    public async Task ORM418_collection_moves_data(string provider)
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM418");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(provider);

        solution.AddProject("App", doc.ExampleFile("schema/app.goql"));

        solution.Write(
            "App/migrations/0001_init.goml",
            doc.ExampleFile("migrations/0001_init.goml")
        );

        var run = new ProjectRun(solution, database);
        WriteInitialLock(solution, "App");
        await run.ApplyAsync();

        var seedSql = database.IsSqlite
            ? """
                INSERT INTO "app.product" ("id", "tags") VALUES (1, '["blue","sale"]');
                """
            : """
                INSERT INTO "app"."product" ("id", "tags") VALUES (1, ARRAY['blue', 'sale']);
                """;

        await database.ExecuteAsync(seedSql);

        var failed = await run.GoodbAsync("create", "--name", "move_tags");
        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write(
            "App/migrations/0002_move_tags.goml",
            doc.FixFile("migrations/0002_move_tags.goml")
        );

        var locked = await run.GoodbAsync("lock");
        await Assert.That(locked.ExitCode).IsEqualTo(0).Because(locked.Transcript);

        await run.ApplyAsync("--allow-destructive");

        var selectSql = database.IsSqlite
            ? """
                SELECT "product_id", "value" FROM "product_tags" ORDER BY "value";
                """
            : """
                SELECT "product_id", "value" FROM "app"."product_tags" ORDER BY "value";
                """;

        var copied = await database.RowsAsync(selectSql);

        await Assert.That(copied).IsEquivalentTo(["1|blue", "1|sale"]);

        var status = await run.StatusAsync("--no-build");
        await Assert.That(status.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM436_external_table_differs()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM436");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        await RequireGoodbAsync(
            solution,
            "migration",
            "baseline",
            "--connection",
            database.ConnectionString
        );

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM523_unknown_policy_role()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM523");
        using var solution = new UserSolution();

        try
        {
            await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

            solution.Write(
                "migrations/0001_init.goml",
                doc.ExampleFile("migrations/0001_init.goml")
            );

            WriteInitialLock(solution);

            var failed = await solution.GoodbAsync(
                ".",
                "migration",
                "apply",
                "--connection",
                database.ConnectionString
            );

            await AssertDiagnosticOutputAsync(failed, doc);

            await database.ExecuteAsync(doc.FixSql[0]);
            await LockAndRequireApplyAsync(solution, database);
        }
        finally
        {
            await DropPostgresRoleAsync("dispatcher");
        }
    }

    [Test]
    public async Task ORM554_policy_lacking()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM554");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        await database.ExecuteAsync(doc.ExampleSql[0]);
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        await RequireGoodbAsync(
            solution,
            "migration",
            "baseline",
            "--connection",
            database.ConnectionString
        );

        var diverged = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(diverged, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM574_index_differs()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM574");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);
        await database.ExecuteAsync(doc.ExampleSql[0]);

        var diverged = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(diverged, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM575_adopted_index_differs()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM575");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));

        solution.Write(
            "migrations/0002_adopt_idx.goml",
            doc.ExampleFile("migrations/0002_adopt_idx.goml")
        );

        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write(
            "migrations/0002_adopt_idx.goml",
            doc.FixFile("migrations/0002_adopt_idx.goml")
        );

        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM598_foreign_key_rule_differs()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM598");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        await database.ExecuteAsync(doc.ExampleSql[0]);
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        await RequireGoodbAsync(
            solution,
            "migration",
            "baseline",
            "--connection",
            database.ConnectionString
        );

        var diverged = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(diverged, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM645_constraint_lacking()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM645");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        await database.ExecuteAsync(doc.ExampleSql[0]);
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        await RequireGoodbAsync(
            solution,
            "migration",
            "baseline",
            "--connection",
            database.ConnectionString
        );

        var diverged = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(diverged, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM665_table_lacking()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM665");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        await RequireGoodbAsync(
            solution,
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await database.ExecuteAsync(doc.ExampleSql[0]);

        var diverged = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(diverged, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    [Test]
    public async Task ORM690_server_without_views()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM690");
        using var solution = new UserSolution();
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        // The page has the whole version of the server, so the image does too.
        await using var older = new PostgreSqlBuilder("postgres:14.25-alpine").Build();
        await older.StartAsync();

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            older.GetConnectionString()
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM699_row_level_security_under_a_materialized_view()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM699");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        await database.ExecuteAsync(doc.ExampleSql[0]);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);
    }

    [Test]
    public async Task ORM691_view_lacking()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM691");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteInitialLock(solution);

        await RequireGoodbAsync(
            solution,
            "migration",
            "apply",
            "--connection",
            database.ConnectionString
        );

        await database.ExecuteAsync(doc.ExampleSql[0]);

        var diverged = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(diverged, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        var ok = await RequireGoodbAsync(
            solution,
            "migration",
            "status",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(ok.Output).Contains("State: UpToDate");
    }

    private static async Task AssertDiagnosticOutputAsync(
        ProcessRun run,
        RuntimeDiagnosticExampleFile doc
    )
    {
        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);

        var combined = CombineStreams(run);
        await Assert.That(combined).Contains(doc.Id).Because(run.Transcript);

        var expected = doc.ExampleOutput;

        await Assert
            .That(combined)
            .IsEqualTo(expected)
            .Because(
                $"Documented output does not match CLI output.\n--- actual ---\n{combined}\n--- expected ---\n{expected}"
            );
    }

    private static string CombineStreams(ProcessRun run) =>
        string.Join("\n", new[] { run.Output.Trim(), run.Error.Trim() }.Where(x => x.Length > 0))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static async Task<ProcessRun> RequireGoodbAsync(
        UserSolution solution,
        params string[] arguments
    )
    {
        var run = await solution.GoodbAsync(".", arguments);
        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);

        return run;
    }

    private static async Task LockAndRequireApplyAsync(
        UserSolution solution,
        ToolDatabase database,
        bool allowDestructive = false
    )
    {
        var lockPath = solution.PathOf("migrations", "migrations.lock");

        if (File.Exists(lockPath))
        {
            await RequireGoodbAsync(solution, "migration", "lock");
        }
        else
        {
            WriteInitialLock(solution);
        }

        var args = allowDestructive
            ? new[]
            {
                "migration",
                "apply",
                "--allow-destructive",
                "--connection",
                database.ConnectionString,
            }
            : new[] { "migration", "apply", "--connection", database.ConnectionString };

        await RequireGoodbAsync(solution, args);
    }

    private static async Task DropPostgresRoleAsync(string roleName)
    {
        await using var connection = new NpgsqlConnection(
            await PostgresServer.ConnectionStringAsync()
        );

        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"DROP ROLE IF EXISTS \"{roleName}\";",
            connection
        );

        await command.ExecuteNonQueryAsync();
    }

    private static void WriteInitialLock(UserSolution solution, string folder = ".")
    {
        var migrationsDir = solution.PathOf(folder, "migrations");

        var files = Directory
            .GetFiles(migrationsDir, "*.goml")
            .Order(StringComparer.Ordinal)
            .ToList();

        var lines = new List<string> { "goodb-migrations 1 naming=snake_case" };

        foreach (var path in files)
        {
            var fileName = Path.GetFileNameWithoutExtension(path);
            var separator = fileName.IndexOf('_');
            var name = fileName[(separator + 1)..];
            var normalized = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);

            var hash = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))
                .ToLowerInvariant();

            lines.Add($"{name} sha256:{hash} 1");
        }

        File.WriteAllText(
            Path.Combine(migrationsDir, "migrations.lock"),
            string.Join("\n", lines) + "\n"
        );
    }

    [GeneratedRegex("^(ORM\\d+)_")]
    private static partial Regex DiagnosticMethodPrefix();
}
