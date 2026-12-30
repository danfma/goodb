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

    // The message passes through more than one hand before it is written: the options go in once.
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

    private static string[] Options() => Given.Split(' ');

    private static async Task ApplyOneAsync(ProjectRun run)
    {
        await run.RunAsync("create", "--name", "create_shop", "--migrations-dir", "changes");
        await run.ApplyAsync(Options());
    }
}
