namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>`goodb migration` run as a user runs it: a process, a real project and a real database.</summary>
[NotInParallel]
public sealed class SchemaOfTheProjectUseCases
{
    private const string Calendar = """
        module agenda;

        entity Event {
          id: Int { constraint primary; }
          name: String;
        }
        """;

    private static readonly string[] BothModules = ["event.id", "event.name"];

    [Test]
    public async Task From_the_first_migration_to_the_second_in_the_folder_of_the_project()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var database = await ToolDatabase.CreateAsync();

        var first = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);
        await Assert
            .That(File.Exists(solution.PathOf("App", "migrations", "0001_init.json")))
            .IsTrue();

        var applied = await solution.GoodbAsync("App", "migration", "apply", "-c", database);
        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        solution.Write("App/schema/app.goql", UserSolution.TasksWithDone);
        var drift = await solution.GoodbAsync("App", "migration", "status", "-c", database);
        await Assert.That(drift.ExitCode).IsEqualTo(0).Because(drift.Transcript);
        await Assert.That(drift.Output).Contains("State: Drift");

        var second = await solution.GoodbAsync("App", "migration", "create", "--name", "done");
        await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Transcript);

        var pending = await solution.GoodbAsync("App", "migration", "status", "-c", database);
        await Assert.That(pending.Output).Contains("State: Pending").Because(pending.Transcript);
        await Assert.That(pending.Output).Contains("0002");

        var appliedAgain = await solution.GoodbAsync("App", "migration", "apply", "-c", database);
        await Assert.That(appliedAgain.ExitCode).IsEqualTo(0).Because(appliedAgain.Transcript);

        var current = await solution.GoodbAsync("App", "migration", "status", "-c", database);
        await Assert.That(current.Output).Contains("State: UpToDate").Because(current.Transcript);
        await Assert.That(current.Output).DoesNotContain("not checked");
        await Assert
            .That(await ToolDatabase.ColumnsAsync(database, "planner"))
            .Contains("task.done");

        var file = solution.PathOf("App", "migrations", "0001_init.json");
        var migration = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(
            file,
            migration.Replace("\"init\"", "\"edited\"", StringComparison.Ordinal)
        );
        var diverged = await solution.GoodbAsync("App", "migration", "status", "-c", database);
        await Assert.That(diverged.ExitCode).IsNotEqualTo(0).Because(diverged.Transcript);
        await Assert.That(diverged.Error).Contains("edited after creation");

        // The tool loads the program of the user; it does not run it.
        await Assert
            .That(Directory.GetFiles(solution.PathOf("App"), "ran", SearchOption.AllDirectories))
            .IsEmpty();
    }

    [Test]
    public async Task The_schemas_of_the_project_and_of_its_libraries_add_up()
    {
        using var solution = new UserSolution();
        solution.AddProject("Entities", Calendar, executable: false);
        solution.AddProject("App", UserSolution.Tasks, references: ["Entities"]);

        // Nothing is built yet, and the tool is told not to build.
        var unbuilt = await solution.GoodbAsync(
            ".",
            "migration",
            "create",
            "--project",
            "App",
            "--no-build"
        );
        await Assert.That(unbuilt.ExitCode).IsNotEqualTo(0).Because(unbuilt.Transcript);
        await Assert.That(unbuilt.Error).Contains("--no-build");

        await ProcessRun.RequireAsync("dotnet", solution.PathOf("App"), "build", "-c", "Release");

        var created = await solution.GoodbAsync(
            ".",
            "migration",
            "create",
            "--project",
            "App/App.csproj",
            "--no-build",
            "--configuration",
            "Release"
        );
        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);

        // --migrations-dir is relative to the folder of the caller, not of the project.
        var file = solution.PathOf("migrations", "0001_migration.json");
        await Assert.That(File.Exists(file)).IsTrue().Because(created.Transcript);
        var migration = await File.ReadAllTextAsync(file);
        await Assert.That(migration).Contains("\"agenda\"");
        await Assert.That(migration).Contains("\"planner\"");
        await Assert
            .That(migration.IndexOf("\"agenda\"", StringComparison.Ordinal))
            .IsLessThan(migration.IndexOf("\"planner\"", StringComparison.Ordinal));

        var database = await ToolDatabase.CreateAsync();
        var applied = await solution.GoodbAsync(".", "migration", "apply", "-c", database);
        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);
        await Assert
            .That(await ToolDatabase.ColumnsAsync(database, "agenda"))
            .IsEquivalentTo(BothModules);

        var unchanged = await solution.GoodbAsync(".", "migration", "create", "--project", "App");
        await Assert
            .That(unchanged.Output)
            .Contains("No schema changes")
            .Because(unchanged.Transcript);

        // Without a project here, status says what it could not check.
        var partial = await solution.GoodbAsync(".", "migration", "status", "-c", database);
        await Assert.That(partial.ExitCode).IsEqualTo(0).Because(partial.Transcript);
        await Assert.That(partial.Output).Contains("State: UpToDate");
        await Assert.That(partial.Output).Contains("Drift: not checked");
    }
}
