using Goodb.Testing.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>077: the tool over a schema that runs on PostgreSQL alone.</summary>
public sealed class PostgreSqlAloneUseCases
{
    private const string Property = "GoodbDatabases";

    // Two tables on PostgreSQL and one on SQLite, and a check that SQLite computes otherwise.
    private const string OnlyOnPostgreSql = """
        module app

        @table("app_item")
        entity Item {
          id: Int @primary
          price: Decimal @check(price * 2 <= 100)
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

    // #417: from another folder, the project that is named says it, and nothing is built for that.
    [Test]
    public async Task Every_command_takes_the_options_of_a_project_and_asks_the_one_that_is_named()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, database: "PostgreSql");
        await using var postgres = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, postgres);
        var created = await run.RunAsync("create", "--name", "init");
        await Assert.That(created.Output).Contains("Building").Because(created.Transcript);
        await File.WriteAllTextAsync(solution.PathOf("local.db"), "");

        string[] ofProject =
        [
            "--project",
            "App",
            "--configuration",
            "Debug",
            "--framework",
            "net10.0",
            "--migrations-dir",
            "App/migrations",
        ];

        Task<ProcessRun> GoodbAsync(params string[] command) =>
            solution.GoodbAsync(".", ["migration", .. command, .. ofProject]);

        foreach (
            var command in new[]
            {
                "apply -c Data_Source=local.db --no-build",
                "status -c Data_Source=local.db --no-build",
                "baseline -c Data_Source=local.db --no-build",
                "mark 1 --applied -c Data_Source=local.db --no-build",
                "mark --converted -c Data_Source=local.db --no-build",
                "script --provider sqlite --no-build",
            }
        )
        {
            var refused = await GoodbAsync(Arguments(command));

            await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
            await Assert.That(refused.Error).Contains(Property).Because(refused.Transcript);
        }

        // All but 'create' build nothing, whether or not they are told so.
        foreach (
            var command in new[]
            {
                "create --no-build",
                "lock --no-build",
                "lock",
                "rebase --move init --no-build",
                "rebase --move init",
                "script --provider postgres --no-build",
                "script --provider postgres",
            }
        )
        {
            var done = await GoodbAsync(Arguments(command));

            await Assert.That(done.ExitCode).IsEqualTo(0).Because(done.Transcript);
            await Assert.That(done.Output).DoesNotContain("Building").Because(done.Transcript);
        }
    }

    // 095: the same the other way round.
    [Test]
    public async Task A_project_of_SQLite_alone_migrates_it_and_refuses_PostgreSQL()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, database: "Sqlite");
        await using var sqlite = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, sqlite);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        var refused = await run.GoodbAsync("script", "--provider", "postgres");

        await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
        await Assert.That(refused.Error).Contains("SQLite alone").Because(refused.Transcript);
        await Assert.That(refused.Error).Contains(Property).Because(refused.Transcript);
    }

    // 095: the compiler reads what the build hands to the generator line by line, so a list over several lines must not
    // come to it as its first line alone.
    [Test]
    [Arguments("\n      PostgreSql;\n      Sqlite\n    ")]
    [Arguments("PostgreSql;&#13;&#10;&#9;Sqlite")]
    [Arguments("PostgreSql<!-- and -->;\n<!-- then -->\nSqlite")]
    [Arguments("PostgreSql%3BSqlite")]
    [Arguments("PostgreSql%3B%0ASqlite")]
    public async Task A_list_written_over_several_lines_gets_the_SQL_of_both(string value)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, database: value);

        var build = await BuildAsync(solution);

        await Assert.That(build.ExitCode).IsEqualTo(0).Because(build.Transcript);

        var generated = Directory
            .EnumerateFiles(solution.PathOf("App", "obj"), "*.g.cs", SearchOption.AllDirectories)
            .Select(x => Path.GetFileName(x))
            .ToList();

        await Assert
            .That(generated.Any(x => x.EndsWith(".PostgreSql.g.cs", StringComparison.Ordinal)))
            .IsTrue()
            .Because(string.Join(", ", generated));

        await Assert
            .That(generated.Any(x => x.EndsWith(".Sqlite.g.cs", StringComparison.Ordinal)))
            .IsTrue()
            .Because(string.Join(", ", generated));
    }

    // 095: '#' starts a comment in that file as ';' does, so what follows it must not be left out without a word.
    [Test]
    public async Task A_list_with_a_sign_of_a_comment_is_refused()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, database: "PostgreSql #Sqlite");

        var build = await BuildAsync(solution);

        await Assert.That(build.ExitCode).IsNotEqualTo(0).Because(build.Transcript);
        await Assert.That(build.Output).Contains("ORM564").Because(build.Transcript);
    }

    // 095: the former name over several lines is told as the former name, as on one line.
    [Test]
    public async Task The_former_name_written_over_several_lines_is_told_as_it()
    {
        using var solution = new UserSolution();

        solution.Write(
            "Directory.Build.props",
            """
            <Project>
              <PropertyGroup>
                <GoodbDatabase>
                  PostgreSql
                </GoodbDatabase>
              </PropertyGroup>
            </Project>
            """
        );

        solution.AddProject("App", UserSolution.Tasks, database: null);

        var build = await BuildAsync(solution);

        await Assert.That(build.ExitCode).IsNotEqualTo(0).Because(build.Transcript);
        await Assert.That(build.Output).Contains("ORM681").Because(build.Transcript);
    }

    // 095: SQLite has no names of constraints in a schema, so two tables may each have one of a name.
    [Test]
    public async Task A_project_of_SQLite_alone_migrates_names_that_only_PostgreSQL_refuses()
    {
        const string schema = """
            module app

            entity A {
              id: Int @primary
              code: String @unique(name: "uq_code")
              other: String @index(name: "ix_other")
            }

            entity B {
              id: Int @primary
              code: String @unique(name: "uq_code")
              other: String @unique(name: "ix_other")
            }
            """;

        using var solution = new UserSolution();
        solution.AddProject("App", schema, database: "Sqlite");
        await using var sqlite = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, sqlite);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        var status = await run.StatusAsync();

        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);
    }

    // 095: the schema of the history, the 63 bytes of a name and the types of an index are limits of PostgreSQL.
    [Test]
    public async Task A_project_of_SQLite_alone_migrates_what_only_PostgreSQL_limits()
    {
        const string start = "n23456789012345678901234567890123456789012345678901234567890123";

        const string before = $$"""
            module app @schema("goodb")

            entity A {
              id: Int @primary
              one: Int @column("{{start}}a")
              document: JsonText @index
            }

            entity B {
              id: Int @primary
              a: A @foreign_key(name: "{{start}}a")
            }
            """;

        const string after = $$"""
            module app @schema("goodb")

            entity A {
              id: Int @primary
              one: Int @column("{{start}}a")
              two: Int? @column("{{start}}b")
              document: JsonText @index
            }

            entity B {
              id: Int @primary
              a: A @foreign_key(name: "{{start}}a")
            }
            """;

        using var solution = new UserSolution();
        solution.AddProject("App", before, database: "Sqlite");
        await using var sqlite = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, sqlite);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await sqlite.ExecuteAsync(
            $$"""INSERT INTO "goodb.a" ("id", "{{start}}a", "document") VALUES (1, 10, '{}')"""
        );

        solution.AddProject("App", after, database: "Sqlite");
        await run.RunAsync("create", "--name", "two");
        await run.ApplyAsync();

        // Two columns, each with a value of its own.
        await sqlite.ExecuteAsync($"""UPDATE "goodb.a" SET "{start}b" = 20""");

        var rows = await sqlite.RowsAsync(
            $"""SELECT count(*) FROM "goodb.a" WHERE "{start}a" = 10 AND "{start}b" = 20"""
        );

        await Assert.That(rows[0]).IsEqualTo("1");

        var status = await run.StatusAsync();

        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);

        solution.AddProject("App", after);
        var both = await run.GoodbAsync("create", "--name", "both");

        await Assert.That(both.ExitCode).IsNotEqualTo(0).Because(both.Transcript);
    }

    // 095: a name that PostgreSQL would cut says nothing of SQLite: where PostgreSQL may run, it is told as it is.
    [Test]
    public async Task A_limit_of_PostgreSQL_is_told_wherever_PostgreSQL_may_run()
    {
        const string schema = """
            module app

            entity A { id: Int @primary }

            entity B {
              id: Int @primary
              a: A @foreign_key(name: "n23456789012345678901234567890123456789012345678901234567890123a")
            }
            """;

        using var solution = new UserSolution();
        solution.AddProject("App", schema, database: "Sqlite");
        await using var sqlite = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, sqlite);
        await run.RunAsync("create", "--name", "init");
        await run.RunAsync("rebase", "--move", "init");
        await run.RunAsync("lock");
        await run.RunAsync("script", "--provider", "sqlite");

        solution.AddProject("App", schema);

        foreach (var command in new[] { "script --provider sqlite", "rebase --move init" })
        {
            var refused = await run.GoodbAsync(command.Split(' '));

            await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
            await Assert.That(refused.Error).Contains("ORM625").Because(refused.Transcript);
        }

        // Without a project, the database that the command is for says it.
        File.Delete(solution.PathOf("App", "App.csproj"));
        await run.RunAsync("script", "--provider", "sqlite");
        await run.ApplyAsync();
        await run.StatusAsync();

        var onPostgreSql = await run.GoodbAsync("script", "--provider", "postgres");

        await Assert.That(onPostgreSql.ExitCode).IsEqualTo(1).Because(onPostgreSql.Transcript);
        await Assert.That(onPostgreSql.Error).Contains("ORM625").Because(onPostgreSql.Transcript);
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
                <GoodbDatabases> postgresql </GoodbDatabases>
              </PropertyGroup>
            </Project>
            """
        );

        solution.AddProject("App", UserSolution.Tasks, database: null);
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
        solution.AddProject("App", UserSolution.Tasks, database: "MySql");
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
            "module todo\nupdate Task t where t.title != \"\" set { t.title = lower(t.title) }\n"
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
            module billing

            entity Invoice {
              id: Int @primary
              prefix: String
              code: String
              price: Decimal?

              rules {
                index(code, where: (price ?? 0) > 0 && prefix + "-" + code != "", name: "ix_live")
              }
            }
            """;

        const string sales = """
            module sales

            entity Quote {
              id: Int @primary
              code: String @index(name: "ix_live")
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

    private static Task<ProcessRun> BuildAsync(UserSolution solution) =>
        ProcessRun.StartAsync(
            "dotnet",
            solution.PathOf("App"),
            ["build", "-nodeReuse:false", "-p:EmitCompilerGeneratedFiles=true"]
        );

    // No argument here holds a space but the connection string, which is written with a '_'.
    private static string[] Arguments(string command) =>
        [.. command.Split(' ').Select(x => x.Replace("Data_Source", "Data Source"))];
}
