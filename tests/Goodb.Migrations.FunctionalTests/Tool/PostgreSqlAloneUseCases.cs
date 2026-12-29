using Goodb.Testing.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>077: the tool over a schema that runs on PostgreSQL alone.</summary>
[NotInParallel]
public sealed class PostgreSqlAloneUseCases
{
    private const string Property = "GoodbDatabase";

    // Two tables on PostgreSQL and one on SQLite, and a check that SQLite computes otherwise.
    private const string OnlyOnPostgreSql = """
        module app;

        @table("app_item")
        entity Item {
          id: Int @primary;
          price: Decimal @check(price * 2 <= 100);
        }
        """;

    [Test]
    public async Task A_project_that_says_it_migrates_PostgreSQL_and_every_command_refuses_SQLite()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", OnlyOnPostgreSql, database: "PostgreSql");
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, postgres);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();
        var status = await run.StatusAsync();
        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);

        // An empty file is a SQLite database, which shows that nothing was run on it.
        await File.WriteAllTextAsync(solution.PathOf("App", "local.db"), "");

        foreach (
            var command in new[]
            {
                "apply -c Data_Source=local.db",
                "status -c Data_Source=local.db",
                "baseline -c Data_Source=local.db",
                "mark 1 --applied -c Data_Source=local.db",
                "script --provider sqlite",
            }
        )
        {
            var refused = await run.GoodbAsync(Arguments(command));

            await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
            await Assert.That(refused.Error).Contains(Property).Because(refused.Transcript);
        }

        await Assert.That(new FileInfo(solution.PathOf("App", "local.db")).Length).IsEqualTo(0);

        await run.RunAsync("script", "--provider", "postgres");
    }

    // Without a project there is only what the files hold to say where they run.
    [Test]
    public async Task Migrations_alone_say_that_only_PostgreSQL_holds_them()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", OnlyOnPostgreSql, database: "PostgreSql");
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        await new ProjectRun(solution, postgres).RunAsync("create", "--name", "init");
        File.Delete(solution.PathOf("App", "App.csproj"));
        var run = new ProjectRun(solution, postgres);

        var refused = await run.GoodbAsync("script", "--provider", "sqlite");
        await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
        await Assert.That(refused.Error).Contains(Property).Because(refused.Transcript);

        await run.ApplyAsync();
    }

    [Test]
    public async Task The_property_changes_no_migration_and_taking_it_away_brings_the_errors_back()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, postgres);
        await run.RunAsync("create", "--name", "init");
        var migration = run.Migration("0001_init.goml");
        var lockText = run.Migration("migrations.lock");

        solution.AddProject("App", UserSolution.Tasks, database: "PostgreSql");
        var same = await run.RunAsync("create");

        await Assert.That(same.Output).Contains("No schema changes.").Because(same.Transcript);
        await Assert.That(run.Migration("0001_init.goml")).IsEqualTo(migration);
        await Assert.That(run.Migration("migrations.lock")).IsEqualTo(lockText);

        solution.AddProject("App", OnlyOnPostgreSql);
        var back = await run.GoodbAsync("create");

        await Assert.That(back.ExitCode).IsNotEqualTo(0).Because(back.Transcript);
        await Assert.That(back.Transcript).Contains("ORM132").Because(back.Transcript);
    }

    [Test]
    public async Task The_tool_reads_Directory_Build_props_overrides_and_warns_on_unknown_values()
    {
        using var solution = new UserSolution();

        solution.Write(
            "Directory.Build.props",
            """
            <Project>
              <PropertyGroup>
                <GoodbDatabase> postgresql </GoodbDatabase>
              </PropertyGroup>
            </Project>
            """
        );

        solution.AddProject("App", UserSolution.Tasks);
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, postgres);

        await run.RunAsync("create", "--name", "init");

        var refusedByProps = await run.GoodbAsync("script", "--provider", "sqlite");
        await Assert.That(refusedByProps.ExitCode).IsEqualTo(1).Because(refusedByProps.Transcript);

        await Assert
            .That(refusedByProps.Error)
            .Contains(Property)
            .Because(refusedByProps.Transcript);

        // An empty property in the project clears Directory.Build.props, as in MSBuild and the language server.
        solution.AddProject("App", UserSolution.Tasks, database: "");
        var cleared = await run.GoodbAsync("script", "--provider", "sqlite");
        await Assert.That(cleared.ExitCode).IsEqualTo(0).Because(cleared.Transcript);

        // An unrecognized value warns ORM564 and does not refuse SQLite.
        solution.AddProject("App", UserSolution.Tasks, database: "Sqlite");
        var unknown = await run.GoodbAsync("script", "--provider", "sqlite");
        await Assert.That(unknown.ExitCode).IsEqualTo(0).Because(unknown.Transcript);
        await Assert.That(unknown.Error).Contains("ORM564").Because(unknown.Transcript);
    }

    // 031 (--strict) + 077: a SQLite-only warning (ORM066) in a migration data statement is suppressed under PostgreSql.
    [Test]
    public async Task Status_strict_ignores_SQLite_only_warnings_in_a_PostgreSQL_alone_project()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, database: "PostgreSql");
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, postgres);

        await run.RunAsync("create", "--name", "init");

        await run.RunAsync("create", "--name", "normalize", "--empty");

        await File.WriteAllTextAsync(
            solution.PathOf("App", "migrations/0002_normalize.goml"),
            "module todo;\nupdate Task t where t.title != \"\" set { t.title = t.title.ToLower() }\n"
        );

        await run.RunAsync("lock");
        await run.ApplyAsync();

        var strict = await run.GoodbAsync(
            "status",
            "--check",
            "--strict",
            "-c",
            postgres.ConnectionString
        );

        await Assert.That(strict.ExitCode).IsEqualTo(0).Because(strict.Transcript);
        await Assert.That(strict.Error).DoesNotContain("ORM066").Because(strict.Transcript);
    }

    // 063 + 077 + 078: ORM574 for an index of a PostgreSQL-alone project, including with status --strict.
    [Test]
    public async Task Status_and_strict_report_ORM574_for_a_missing_or_altered_index_in_a_PostgreSQL_alone_project()
    {
        const string billing = """
            module billing;

            entity Invoice {
              id: Int @primary;
              prefix: String;
              code: String;
              price: Decimal?;

              rules {
                index(code, where: (price ?? 0) > 0 && prefix + "-" + code != "", name: "ix_live");
              }
            }
            """;

        const string sales = """
            module sales;

            entity Quote {
              id: Int @primary;
              code: String @index(name: "ix_live");
            }
            """;

        using var solution = new UserSolution();
        solution.AddProject("App", billing, database: "PostgreSql");
        solution.Write("App/schema/sales.goql", sales);
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, postgres);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        var healthy = await run.GoodbAsync(
            "status",
            "--check",
            "--strict",
            "-c",
            postgres.ConnectionString
        );

        await Assert.That(healthy.ExitCode).IsEqualTo(0).Because(healthy.Transcript);
        await Assert.That(healthy.Output).Contains("State: UpToDate").Because(healthy.Transcript);

        // Drop the PostgreSQL-only partial index; both status and status --strict report Diverged with ORM574.
        await postgres.ExecuteAsync("DROP INDEX billing.ix_live");

        var diverged = await run.GoodbAsync("status", "-c", postgres.ConnectionString);

        await Assert.That(diverged.ExitCode).IsEqualTo(1).Because(diverged.Transcript);
        await Assert.That(diverged.Output).Contains("State: Diverged").Because(diverged.Transcript);
        await Assert.That(diverged.Error).Contains("ORM574").Because(diverged.Transcript);
        await Assert.That(diverged.Error).Contains("COALESCE").Because(diverged.Transcript);

        var strict = await run.GoodbAsync("status", "--strict", "-c", postgres.ConnectionString);

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).Contains("State: Diverged").Because(strict.Transcript);
        await Assert.That(strict.Error).Contains("ORM574").Because(strict.Transcript);
    }

    // No argument here holds a space but the connection string, which is written with a '_'.
    private static string[] Arguments(string command) =>
        [.. command.Split(' ').Select(x => x.Replace("Data_Source", "Data Source"))];
}
