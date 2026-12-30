namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// The commands that a message tells to run carry the <c>--history-schema</c> and <c>--migrations-dir</c> of the command
/// in use: copied without them, a <c>mark</c> would act on another history.
/// </summary>
[NotInParallel]
public sealed class CommandInMessageUseCases
{
    private const string Shop = """
        module shop

        entity Customer {
          id: Int @primary
        }
        """;

    private const string Given = "--history-schema other --migrations-dir changes";

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_changed_migration_gives_commands_with_the_options_that_were_given(
        string provider
    )
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await ApplyOneAsync(run);
        var file = solution.PathOf("App", "changes", "0001_create_shop.goml");
        await File.AppendAllTextAsync(file, "# edited\n");

        var status = await run.GoodbAsync([
            "status",
            "--no-build",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert
            .That(status.Error)
            .Contains($"'goodb migration mark <name> --forget {Given}'")
            .Because(status.Transcript);

        await Assert
            .That(status.Error)
            .Contains($"'goodb migration mark <name> --applied {Given}'")
            .Because(status.Transcript);

        // 'lock' has no history.
        await Assert
            .That(status.Error)
            .Contains("'goodb migration lock --migrations-dir changes'")
            .Because(status.Transcript);

        var apply = await run.GoodbAsync([
            "apply",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert
            .That(apply.Error)
            .Contains($"'goodb migration mark <name> --forget {Given}'")
            .Because(apply.Transcript);
    }

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_renamed_migration_gives_commands_with_the_options_that_were_given(
        string provider
    )
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await ApplyOneAsync(run);
        var folder = solution.PathOf("App", "changes");
        var file = Path.Combine(folder, "0001_create_shop.goml");
        File.Move(file, Path.Combine(folder, "0001_renamed.goml"));
        var lockFile = Path.Combine(folder, "migrations.lock");
        var lines = await File.ReadAllTextAsync(lockFile);
        await File.WriteAllTextAsync(lockFile, lines.Replace("create_shop ", "renamed "));

        var status = await run.GoodbAsync([
            "status",
            "--no-build",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert
            .That(status.Error)
            .Contains($"'goodb migration mark create_shop --forget {Given}'")
            .Because(status.Transcript);

        await Assert
            .That(status.Error)
            .Contains($"'goodb migration mark renamed --applied {Given}'")
            .Because(status.Transcript);
    }

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_refused_forget_gives_commands_with_the_options_that_were_given(
        string provider
    )
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");

        await run.RunAsync(
            "create",
            "--empty",
            "--name",
            "add_name",
            "--migrations-dir",
            "changes"
        );

        solution.Write(
            "App/changes/0002_add_name.goml",
            "module shop\nalter entity Customer { add name: String? }\n"
        );

        await run.RunAsync("lock", "--migrations-dir", "changes");
        await run.ApplyAsync(Options());

        var forget = await run.GoodbAsync([
            "mark",
            "create_shop",
            "--forget",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert.That(forget.ExitCode).IsEqualTo(1).Because(forget.Transcript);

        await Assert
            .That(forget.Error)
            .Contains($"'goodb migration mark <name> --forget {Given}'")
            .Because(forget.Transcript);

        await Assert
            .That(forget.Error)
            .Contains($"'goodb migration mark <name> --applied {Given}'")
            .Because(forget.Transcript);
    }

    // The command refuses its own arguments here, before any database: the options are in its command once.
    [Test]
    public async Task A_mark_without_its_migration_gives_the_options_once()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);

        var mark = await run.GoodbAsync(["mark", "--applied", .. Options()]);

        await Assert
            .That(mark.Error)
            .Contains($"'goodb migration mark <number or name> --applied {Given}'")
            .Because(mark.Transcript);
    }

    // The statements are cited as the file has them, the one that failed and those that ran: what a literal of the
    // user quotes is not a command of the message.
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task Cited_SQL_is_left_as_it_is(string provider)
    {
        const string Kept = "CREATE TABLE kept (note TEXT DEFAULT 'goodb migration apply')";
        const string Failing = "INSERT INTO nowhere VALUES ('goodb migration apply')";

        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");

        await run.RunAsync("create", "--empty", "--name", "broken", "--migrations-dir", "changes");

        solution.Write(
            "App/changes/0002_broken.goml",
            $"without transaction\nsql {{ {Kept} }}\nsql {{ {Failing} }}\n"
        );

        await run.RunAsync("lock", "--migrations-dir", "changes");

        var apply = await run.GoodbAsync([
            "apply",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert.That(apply.ExitCode).IsEqualTo(1).Because(apply.Transcript);
        await Assert.That(apply.Error).Contains("SQL: " + Failing).Because(apply.Transcript);
        await Assert.That(apply.Error).Contains("ran and stay: " + Kept).Because(apply.Transcript);
    }

    [Test]
    public async Task Commands_without_a_history_take_only_the_directory_quoted_for_a_shell()
    {
        const string Folder = "my changes";
        const string Completed = "--migrations-dir \"my changes\"";
        var options = new[] { "--history-schema", "other", "--migrations-dir", Folder };

        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", Folder);
        await run.ApplyAsync(options);
        run.Schema(Shop.Replace("id: Int @primary", "id: Int @primary\n  name: String?"));

        var status = await run.StatusAsync(options);

        await Assert
            .That(status.Output)
            .Contains($"'goodb migration create {Completed}'")
            .Because(status.Transcript);

        solution.Write($"App/{Folder}/migrations.lock", "<<<<<<< HEAD\n");

        var apply = await run.GoodbAsync([
            "apply",
            "--connection",
            database.ConnectionString,
            .. options,
        ]);

        await Assert
            .That(apply.Error)
            .Contains($"'goodb migration rebase {Completed}'")
            .Because(apply.Transcript);
    }

    [Test]
    public async Task A_refused_create_gives_the_empty_one_with_the_directory_that_was_given()
    {
        using var solution = new UserSolution();

        solution.AddProject(
            "App",
            Shop.Replace("id: Int @primary", "id: Int @primary\n  tags: Set<String>")
        );

        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");

        run.Schema(
            Shop.Replace(
                "id: Int @primary",
                "id: Int @primary\n  tags: Set<String>(table: \"customer_tags\")"
            )
        );

        var refused = await run.GoodbAsync([
            "create",
            "--name",
            "move_tags",
            "--migrations-dir",
            "changes",
        ]);

        await Assert
            .That(refused.Error)
            .Contains("'goodb migration create --empty --migrations-dir changes'")
            .Because(refused.Transcript);
    }

    // The statement as it was applied and as the file has it now are both cited.
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_refused_conversion_leaves_the_SQL_that_it_cites(string provider)
    {
        const string Applied = "SELECT 'goodb migration apply'";
        const string Converted = "SELECT 'goodb migration apply', 2";

        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");
        await run.RunAsync("create", "--empty", "--name", "seed", "--migrations-dir", "changes");
        solution.Write("App/changes/0002_seed.goml", $"sql {{ {Applied} }}\n");
        await run.RunAsync("lock", "--migrations-dir", "changes");
        await run.ApplyAsync(Options());
        solution.Write("App/changes/0002_seed.goml", $"sql {{ {Converted} }}\n");
        await run.RunAsync("lock", "--migrations-dir", "changes");

        var mark = await run.GoodbAsync([
            "mark",
            "--converted",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert.That(mark.ExitCode).IsEqualTo(1).Because(mark.Transcript);
        await Assert.That(mark.Error).Contains("does not run what it ran").Because(mark.Transcript);
        await Assert.That(mark.Error).Contains(Applied + "\n").Because(mark.Transcript);
        await Assert.That(mark.Error).Contains(Converted).Because(mark.Transcript);
    }

    // The database says this one, so the script has to hold the whole command. The name tries the two places that
    // read it: a literal of SQL, and the format of RAISE.
    [Test]
    public async Task A_script_refuses_an_older_history_with_the_options_it_was_made_with()
    {
        const string Command =
            "'goodb migration baseline --history-schema \"o'th%r\" --migrations-dir changes'";

        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");

        var script = await run.RunAsync(
            "script",
            "--provider",
            "postgres",
            "--history-schema",
            "o'th%r",
            "--migrations-dir",
            "changes"
        );

        await database.ExecuteAsync(
            "CREATE TABLE public.goodb_migration_history (id INTEGER); "
                + "INSERT INTO public.goodb_migration_history VALUES (1)"
        );

        var said = await database.RunWithPsqlAsync(script.Output);

        await Assert.That(said).Contains("ORM246").And.Contains(Command).Because(script.Output);
    }

    [Test]
    public async Task A_script_that_cannot_rebuild_gives_mark_with_the_options_that_were_given()
    {
        using var solution = new UserSolution();

        solution.AddProject(
            "App",
            Shop.Replace("id: Int @primary", "id: Int @primary\n  name: String")
        );

        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");

        await run.RunAsync(
            "create",
            "--empty",
            "--name",
            "optional_name",
            "--migrations-dir",
            "changes"
        );

        solution.Write(
            "App/changes/0002_optional_name.goml",
            "module shop\nalter entity Customer { alter name: String? }\n"
        );

        await run.RunAsync("lock", "--migrations-dir", "changes");

        var script = await run.GoodbAsync(["script", "--provider", "sqlite", .. Options()]);

        await Assert.That(script.ExitCode).IsEqualTo(1).Because(script.Transcript);

        await Assert
            .That(script.Error)
            .Contains($"'goodb migration mark <name> --applied {Given}'")
            .Because(script.Transcript);
    }

    [Test]
    public async Task The_warning_of_JSON_migrations_gives_baseline_with_the_options_that_were_given()
    {
        using var solution = new UserSolution();
        solution.Write("changes/0001_init.json", "{}");

        var script = await solution.GoodbAsync(
            ".",
            ["migration", "script", "--provider", "sqlite", .. Options()]
        );

        await Assert
            .That(script.Error)
            .Contains($"'goodb migration baseline {Given}'")
            .Because(script.Transcript);
    }

    private static string[] Options() => Given.Split(' ');

    private static async Task ApplyOneAsync(ProjectRun run)
    {
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");
        await run.ApplyAsync(Options());
    }
}
