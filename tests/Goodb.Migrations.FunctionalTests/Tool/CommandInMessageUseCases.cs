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

    // The failed statement is cited as the file has it: a literal of the user is not a command of the message, and
    // 'script' is written with its options by the message that gives it, never completed afterwards.
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task Cited_SQL_is_left_as_it_is(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");

        await run.RunAsync("create", "--empty", "--name", "broken", "--migrations-dir", "changes");

        solution.Write(
            "App/changes/0002_broken.goml",
            "sql { INSERT INTO nowhere VALUES ('migration apply failed', 'goodb migration script') }\n"
        );

        await run.RunAsync("lock", "--migrations-dir", "changes");

        var apply = await run.GoodbAsync([
            "apply",
            "--connection",
            database.ConnectionString,
            .. Options(),
        ]);

        await Assert.That(apply.ExitCode).IsEqualTo(1).Because(apply.Transcript);

        await Assert
            .That(apply.Error)
            .Contains("VALUES ('migration apply failed', 'goodb migration script')")
            .Because(apply.Transcript);
    }

    [Test]
    public async Task Commands_without_a_history_take_only_the_directory_quoted_for_a_shell()
    {
        const string Folder = "my changes";
        const string Completed = "--migrations-dir \"my changes\"";
        string[] options = ["--history-schema", "other", "--migrations-dir", Folder];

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

    private static string[] Options() => Given.Split(' ');

    private static async Task ApplyOneAsync(ProjectRun run)
    {
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");
        await run.ApplyAsync(Options());
    }
}
