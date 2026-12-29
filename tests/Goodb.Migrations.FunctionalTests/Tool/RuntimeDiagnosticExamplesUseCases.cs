using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Proves every runtime migration diagnostic example under <c>docs/diagnostics/examples/</c>
/// (<c>verify: runtime</c>) against real SQLite or PostgreSQL databases via the <c>goodb</c> CLI,
/// verifying both the user-visible diagnostic output and that the documented fix succeeds.
/// </summary>
[NotInParallel]
public sealed class RuntimeDiagnosticExamplesUseCases
{
    private static readonly string[] ProvedRuntimeIds =
    [
        "ORM240",
        "ORM241",
        "ORM242",
        "ORM243",
        "ORM244",
        "ORM245",
        "ORM246",
        "ORM249",
        "ORM250",
        "ORM251",
        "ORM252",
        "ORM253",
        "ORM254",
        "ORM418",
        "ORM436",
        "ORM523",
        "ORM554",
        "ORM574",
        "ORM575",
        "ORM598",
    ];

    [Test]
    public async Task Every_runtime_diagnostic_example_is_proved()
    {
        var discovered = RuntimeDiagnosticExampleFile.DiscoverRuntimeIds();

        await Assert.That(discovered).IsEquivalentTo(ProvedRuntimeIds);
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
        WriteLock(solution);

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
        WriteLock(solution);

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
        WriteLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--allow-destructive",
            "--connection",
            database.ConnectionString
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        File.Delete(solution.PathOf("migrations", "0002_free_y.goml"));
        File.Delete(solution.PathOf("migrations", "0003_add_y.goml"));
        File.Delete(solution.PathOf("migrations", "migrations.lock"));

        solution.Write("migrations/0002_add_y.goml", doc.FixFile("migrations/0002_add_y.goml"));
        solution.Write("migrations/0003_drop_x.goml", doc.FixFile("migrations/0003_drop_x.goml"));
        await LockAndRequireApplyAsync(solution, database, allowDestructive: true);
    }

    [Test]
    public async Task ORM243_no_sql_for_database()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM243");
        using var solution = new UserSolution();

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteLock(solution);

        var failed = await solution.GoodbAsync(".", "migration", "script", "--provider", "sqlite");
        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write("migrations/0001_init.goml", doc.FixFile("migrations/0001_init.goml"));
        WriteLock(solution);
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

        WriteLock(solution);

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

        WriteLock(solution);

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
        WriteLock(solution);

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

        WriteLock(solution);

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

        WriteLock(solution);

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
        WriteLock(solution);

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
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        await LockAndRequireApplyAsync(solution, database);

        var roleName = $"app_user_{Guid.NewGuid():N}";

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
        WriteLock(solution);

        var failed = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "--connection",
            plainConnection
        );

        await AssertDiagnosticOutputAsync(failed, doc);

        await database.ExecuteAsync(doc.FixSql[0]);

        await RequireGoodbAsync(solution, "migration", "apply", "--connection", plainConnection);
    }

    [Test]
    public async Task ORM254_extension_not_available()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM254");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteLock(solution);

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
    public async Task ORM418_collection_moves_data()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM418");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        solution.AddProject("App", doc.ExampleFile("schema/app.goql"));

        solution.Write(
            "App/migrations/0001_init.goml",
            doc.ExampleFile("migrations/0001_init.goml")
        );

        var run = new ProjectRun(solution, database);
        WriteLock(solution, "App");
        await run.ApplyAsync();

        var failed = await run.GoodbAsync("create", "--name", "move_tags");
        await AssertDiagnosticOutputAsync(failed, doc);

        solution.Write(
            "App/migrations/0002_move_tags.goml",
            doc.FixFile("migrations/0002_move_tags.goml")
        );

        WriteLock(solution, "App");
        await run.ApplyAsync("--allow-destructive");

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
        WriteLock(solution);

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

    [Test]
    public async Task ORM523_unknown_policy_role()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM523");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteLock(solution);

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

    [Test]
    public async Task ORM554_policy_lacking()
    {
        var doc = RuntimeDiagnosticExampleFile.Load("ORM554");
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        await database.ExecuteAsync(doc.ExampleSql[0]);
        solution.Write("migrations/0001_init.goml", doc.ExampleFile("migrations/0001_init.goml"));
        WriteLock(solution);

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

        WriteLock(solution);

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
        WriteLock(solution);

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
        WriteLock(solution);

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

    private static void WriteLock(UserSolution solution, string folder = ".")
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
}
