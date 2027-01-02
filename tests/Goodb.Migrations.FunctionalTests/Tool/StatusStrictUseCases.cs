using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// <c>goodb migration status --strict</c>: turns any warning or error of <c>status</c> into exit code 1 with one extra line
/// explaining why, while leaving output and behaviour without <c>--strict</c> unchanged.
/// </summary>
public sealed class StatusStrictUseCases
{
    private const string Policed = """
        module app

        session tenant_id: Uuid

        entity Note {
          id: Int @primary
          tenant_id: Uuid

          rules {
            postgres::policy(tenant_id == session.tenant_id)
          }
        }
        """;

    private const string Shop = """
        module shop

        entity Customer {
          id: Int @primary
        }
        """;

    [Test]
    public async Task Strict_fails_on_an_extra_permissive_policy_and_passes_once_it_is_dropped()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Policed);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await database.ExecuteAsync(
            "CREATE POLICY extra_open ON app.note FOR SELECT USING (true);"
        );

        var relaxed = await run.GoodbAsync(
            "status",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Output).Contains("State: UpToDate");
        await Assert.That(relaxed.Error).Contains("warning:").And.Contains("\"extra_open\"");

        var strict = await run.GoodbAsync(
            "status",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);

        var relaxedErrorLines = NonEmptyLines(relaxed.Error);
        var strictErrorLines = NonEmptyLines(strict.Error);

        await Assert.That(strictErrorLines.Length).IsEqualTo(relaxedErrorLines.Length + 1);

        await Assert
            .That(strictErrorLines[..relaxedErrorLines.Length])
            .IsEquivalentTo(relaxedErrorLines);

        await Assert.That(strictErrorLines[^1]).Contains("--strict");

        await database.ExecuteAsync("DROP POLICY extra_open ON app.note;");

        var clean = await run.GoodbAsync(
            "status",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(clean.ExitCode).IsEqualTo(0).Because(clean.Transcript);
        await Assert.That(clean.Output).Contains("State: UpToDate");
        await Assert.That(clean.Error.Trim()).IsEmpty();
    }

    // #465.
    [Test]
    public async Task Strict_fails_on_row_level_security_without_a_policy_and_passes_once_it_is_off()
    {
        using var solution = new UserSolution();

        solution.AddProject(
            "App",
            """
            module app

            entity Title {
              id: Int @primary
            }
            """
        );

        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();
        await database.ExecuteAsync("ALTER TABLE app.title ENABLE ROW LEVEL SECURITY;");

        var relaxed = await StatusAsync();

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Output).Contains("State: UpToDate");

        await Assert
            .That(relaxed.Error)
            .Contains("warning:")
            .And.Contains("Table \"app\".\"title\" has row level security enabled and no policy")
            .And.Contains("`ALTER TABLE \"app\".\"title\" DISABLE ROW LEVEL SECURITY`");

        var strict = await StatusAsync("--strict");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);

        await database.ExecuteAsync("ALTER TABLE \"app\".\"title\" DISABLE ROW LEVEL SECURITY");

        var clean = await StatusAsync("--strict");

        await Assert.That(clean.ExitCode).IsEqualTo(0).Because(clean.Transcript);
        await Assert.That(clean.Error.Trim()).IsEmpty();

        Task<ProcessRun> StatusAsync(params string[] options) =>
            run.GoodbAsync([
                "status",
                .. options,
                "--no-build",
                "--connection",
                database.ConnectionString,
            ]);
    }

    [Test]
    public async Task Strict_fails_with_ORM554_when_FORCE_is_removed_by_hand_and_passes_once_restored()
    {
        const string forced = """
            module app

            session tenant_id: Uuid

            entity Venue {
              id: Int @primary
              tenant_id: Uuid

              rules {
                postgres::policy(tenant_id == session.tenant_id, force: true)
              }
            }
            """;

        using var solution = new UserSolution();
        solution.AddProject("App", forced);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await database.ExecuteAsync("ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;");

        var strict = await run.GoodbAsync(
            "status",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).Contains("State: Diverged");
        await Assert.That(strict.Error).Contains("ORM554").And.Contains("FORCE ROW LEVEL SECURITY");

        await database.ExecuteAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");

        var restored = await run.GoodbAsync(
            "status",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(restored.ExitCode).IsEqualTo(0).Because(restored.Transcript);
        await Assert.That(restored.Output).Contains("State: UpToDate");
        await Assert.That(restored.Error.Trim()).IsEmpty();
    }

    [Test]
    public async Task Strict_fails_on_a_stale_migration_hash_warning()
    {
        using var solution = new UserSolution();
        WriteMigration(solution, "0001_init.goml", "create module m\n");
        solution.Write("migrations/0001_init.goml", "# edited\ncreate module m\n");

        var relaxed = await solution.GoodbAsync(".", "migration", "status");
        var strict = await solution.GoodbAsync(".", "migration", "status", "--strict");

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("warning ORM235");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);
        await Assert.That(strict.Error).Contains("warning ORM235").And.Contains("--strict");

        await solution.GoodbAsync(".", "migration", "lock");
        var locked = await solution.GoodbAsync(".", "migration", "status", "--strict");

        await Assert.That(locked.ExitCode).IsEqualTo(0).Because(locked.Transcript);
        await Assert.That(locked.Error.Trim()).IsEmpty();
    }

    // Without the option it is said, and 'status' ends with 0.
    [Test]
    public async Task Strict_fails_on_a_todo_that_is_left()
    {
        using var solution = new UserSolution();
        WriteMigration(solution, "0001_init.goml", "create module m\ntodo;\n");

        var relaxed = await solution.GoodbAsync(".", "migration", "status");
        var strict = await solution.GoodbAsync(".", "migration", "status", "--strict");

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("ORM237");
        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);
        await Assert.That(strict.Error).Contains("--strict");
    }

    [Test]
    public async Task Strict_fails_on_a_missing_sqlite_database_warning()
    {
        using var solution = new UserSolution();
        WriteMigration(solution, "0001_init.goml", "create module m\n");
        var connection = $"Data Source={solution.PathOf("none.db")}";

        var relaxed = await solution.GoodbAsync(".", "migration", "status", "-c", connection);

        var strict = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--strict",
            "-c",
            connection
        );

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("warning: There is no database");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);

        await Assert
            .That(strict.Error)
            .Contains("warning: There is no database")
            .And.Contains("--strict");
    }

    [Test]
    public async Task Strict_fails_on_a_skipped_dialect_sql_warning()
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        var first = "create module m\ncreate entity A { id: Int @primary }\n";
        var second = "module m\npostgres::sql { SELECT 1; }\n";
        WriteMigrations(solution, ("0001_first.goml", first), ("0002_second.goml", second));

        var relaxed = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        var strict = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--strict",
            "-c",
            database.ConnectionString
        );

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("warning:").And.Contains("PostgreSQL alone");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);
        await Assert.That(strict.Error).Contains("--strict");
    }

    [Test]
    public async Task Strict_fails_on_a_reordered_sql_warning()
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        var first = "create module m\ncreate entity A { id: Int @primary }\n";
        var sql = "module m\nsql { SELECT 1; }\n";
        WriteMigrations(solution, ("0001_first.goml", first), ("0002_sql.goml", sql));
        await solution.GoodbAsync(".", "migration", "apply", "-c", database.ConnectionString);

        var inserted = "module m\ncreate entity B { id: Int @primary }\n";
        File.Delete(solution.PathOf("migrations/0002_sql.goml"));

        WriteMigrations(
            solution,
            ("0001_first.goml", first),
            ("0002_inserted.goml", inserted),
            ("0003_sql.goml", sql)
        );

        var relaxed = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        var strict = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--strict",
            "-c",
            database.ConnectionString
        );

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("warning:").And.Contains("another order");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);
        await Assert.That(strict.Error).Contains("--strict");
    }

    [Test]
    public async Task Strict_fails_on_an_unholdable_policy_warning_on_sqlite()
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);

        await database.ExecuteAsync(
            "CREATE TABLE \"brand\" (tenant_id TEXT NOT NULL, id TEXT NOT NULL, PRIMARY KEY (tenant_id, id))"
        );

        var external =
            "create module app\n"
            + "external @table(\"brand\") entity Brand { tenant_id: Uuid; id: Uuid; rules { primary(tenant_id, id); } }\n";

        var adopted =
            "module app\n"
            + "create session tenant_id: Uuid\n"
            + "adopt @table(\"brand\") "
            + "entity Brand { tenant_id: Uuid; id: Uuid; rules { primary(tenant_id, id); policy(tenant_id == session.tenant_id) } }\n";

        WriteMigrations(solution, ("0001_ext.goml", external), ("0002_adopt.goml", adopted));

        var applied = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );

        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        var relaxed = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        var strict = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "--strict",
            "-c",
            database.ConnectionString
        );

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("warning:").And.Contains("SQLite cannot hold");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);
        await Assert.That(strict.Error).Contains("SQLite cannot hold").And.Contains("--strict");
    }

    [Test]
    public async Task Strict_fails_on_earlier_json_migrations_warning()
    {
        using var solution = new UserSolution();
        solution.Write("migrations/0001_init.json", "{}");

        var relaxed = await solution.GoodbAsync(".", "migration", "status");
        var strict = await solution.GoodbAsync(".", "migration", "status", "--strict");

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Error).Contains("warning:").And.Contains("JSON migrations");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).IsEqualTo(relaxed.Output);
        await Assert.That(strict.Error).Contains("JSON migrations").And.Contains("--strict");
    }

    [Test]
    public async Task Help_of_status_names_strict_and_apply_and_baseline_do_not()
    {
        using var solution = new UserSolution();

        var statusHelp = await solution.GoodbAsync(".", "migration", "status", "--help");
        var applyHelp = await solution.GoodbAsync(".", "migration", "apply", "--help");
        var baselineHelp = await solution.GoodbAsync(".", "migration", "baseline", "--help");

        await Assert.That(statusHelp.ExitCode).IsEqualTo(0).Because(statusHelp.Transcript);
        await Assert.That(statusHelp.Output).Contains("--strict");

        await Assert.That(applyHelp.ExitCode).IsEqualTo(0).Because(applyHelp.Transcript);
        await Assert.That(applyHelp.Output).DoesNotContain("--strict");

        await Assert.That(baselineHelp.ExitCode).IsEqualTo(0).Because(baselineHelp.Transcript);
        await Assert.That(baselineHelp.Output).DoesNotContain("--strict");
    }

    [Test]
    public async Task Strict_without_warnings_passes_on_up_to_date_database()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        var status = await run.StatusAsync("--strict", "--check", "--no-build");

        await Assert.That(status.Output).Contains("State: UpToDate");
        await Assert.That(status.Error.Trim()).IsEmpty();
    }

    private static string[] NonEmptyLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static void WriteMigration(UserSolution solution, string fileName, string text) =>
        WriteMigrations(solution, (fileName, text));

    private static void WriteMigrations(
        UserSolution solution,
        params (string FileName, string Text)[] files
    )
    {
        var lockText = new StringBuilder("goodb-migrations 1 naming=snake_case\n");

        foreach (var (fileName, text) in files)
        {
            solution.Write($"migrations/{fileName}", text);
            var name = Path.GetFileNameWithoutExtension(fileName)[5..];
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

            lockText.Append(CultureInfo.InvariantCulture, $"{name} sha256:{hash} 1\n");
        }

        solution.Write("migrations/migrations.lock", lockText.ToString());
    }
}
