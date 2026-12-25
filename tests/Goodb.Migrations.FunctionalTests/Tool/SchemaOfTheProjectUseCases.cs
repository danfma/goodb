using Goodb.Testing.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>`goodb migration` run as a user runs it: a process, a real project and a real database.</summary>
[NotInParallel]
public sealed class SchemaOfTheProjectUseCases
{
    private const string Calendar = """
        module agenda;

        entity Event {
          @primary id: Int;
          name: String;
        }
        """;

    private static readonly string[] BothModules = ["event.id", "event.name"];

    [Test]
    public async Task From_the_first_migration_to_the_second_in_the_folder_of_the_project()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        await using var database = await PostgresDatabase.CreateAsync();

        var none = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        await Assert.That(none.ExitCode).IsEqualTo(0).Because(none.Transcript);
        await Assert.That(none.Output).Contains("State: Drift");
        await Assert.That(none.Error).Contains("There is no folder of migrations");

        var first = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);

        await Assert
            .That(File.Exists(solution.PathOf("App", "migrations", "0001_init.json")))
            .IsTrue();

        var applied = await solution.GoodbAsync(
            "App",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );

        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        solution.Write("App/schema/app.goql", UserSolution.TasksWithDone);

        var drift = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        await Assert.That(drift.ExitCode).IsEqualTo(0).Because(drift.Transcript);
        await Assert.That(drift.Output).Contains("State: Drift");

        var second = await solution.GoodbAsync("App", "migration", "create", "--name", "done");
        await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Transcript);

        var pending = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        await Assert.That(pending.Output).Contains("State: Pending").Because(pending.Transcript);
        await Assert.That(pending.Output).Contains("0002");

        var appliedAgain = await solution.GoodbAsync(
            "App",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );

        await Assert.That(appliedAgain.ExitCode).IsEqualTo(0).Because(appliedAgain.Transcript);

        var current = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        await Assert.That(current.Output).Contains("State: UpToDate").Because(current.Transcript);
        await Assert.That(current.Output).DoesNotContain("not checked");

        await Assert
            .That(await ToolDatabase.ColumnsAsync(database.ConnectionString, "planner"))
            .Contains("task.done");

        var file = solution.PathOf("App", "migrations", "0001_init.json");
        var migration = await File.ReadAllTextAsync(file);

        await File.WriteAllTextAsync(
            file,
            migration.Replace("\"init\"", "\"edited\"", StringComparison.Ordinal)
        );

        var diverged = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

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

        await using var database = await PostgresDatabase.CreateAsync();

        var applied = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );

        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        await Assert
            .That(await ToolDatabase.ColumnsAsync(database.ConnectionString, "agenda"))
            .IsEquivalentTo(BothModules);

        var unchanged = await solution.GoodbAsync(".", "migration", "create", "--project", "App");

        await Assert
            .That(unchanged.Output)
            .Contains("No schema changes")
            .Because(unchanged.Transcript);

        // Without a project here, status says what it could not check.
        var partial = await solution.GoodbAsync(
            ".",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );

        await Assert.That(partial.ExitCode).IsEqualTo(0).Because(partial.Transcript);
        await Assert.That(partial.Output).Contains("State: UpToDate");
        await Assert.That(partial.Output).Contains("Drift: not checked");
    }

    [Test]
    public async Task A_schema_that_comes_in_a_package_is_read_too()
    {
        using var solution = new UserSolution();
        solution.AddProject("Entities", Calendar, executable: false);
        solution.AddProject("App", UserSolution.Tasks);

        // The package does not ask for Goodb.Abstractions, which is not published: the app refers to it.
        var library = solution.PathOf("Entities", "Entities.csproj");
        var project = await File.ReadAllTextAsync(library);

        await File.WriteAllTextAsync(
            library,
            project.Replace(
                "Goodb.Abstractions.csproj\"",
                "Goodb.Abstractions.csproj\" PrivateAssets=\"all\"",
                StringComparison.Ordinal
            )
        );

        await ProcessRun.RequireAsync(
            "dotnet",
            solution.PathOf("Entities"),
            "pack",
            "-o",
            solution.PathOf("feed")
        );

        solution.Write(
            "nuget.config",
            """
            <configuration>
              <packageSources>
                <add key="local" value="feed" />
              </packageSources>
            </configuration>
            """
        );

        var app = solution.PathOf("App", "App.csproj");
        var application = await File.ReadAllTextAsync(app);

        // Its own packages folder, or the package of an earlier run would stand in for this one. By the property of this
        // project: NUGET_PACKAGES wins over nuget.config, and would also move the packages of the repository's projects.
        await File.WriteAllTextAsync(
            app,
            application.Replace(
                "</Project>",
                """
                  <PropertyGroup>
                    <RestorePackagesPath>../packages</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Entities" Version="1.0.0" />
                  </ItemGroup>
                </Project>
                """,
                StringComparison.Ordinal
            )
        );

        var created = await solution.GoodbAsync("App", "migration", "create", "--name", "init");

        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);

        var migration = await File.ReadAllTextAsync(
            solution.PathOf("App", "migrations", "0001_init.json")
        );

        await Assert.That(migration).Contains("\"agenda\"");
        await Assert.That(migration).Contains("\"planner\"");
    }

    // The property for several frameworks, with one in it.
    [Test]
    public async Task A_project_that_lists_a_single_framework()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var file = solution.PathOf("App", "App.csproj");
        var project = await File.ReadAllTextAsync(file);

        await File.WriteAllTextAsync(
            file,
            project.Replace("TargetFramework>", "TargetFrameworks>", StringComparison.Ordinal)
        );

        var created = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);
    }

    // MSBuild builds for the framework of the project, and the list of its folder does not count.
    [Test]
    public async Task A_project_with_a_framework_of_its_own_in_a_folder_that_lists_others()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);

        solution.Write(
            "Directory.Build.props",
            """
            <Project>
              <PropertyGroup><TargetFrameworks>net10.0;net10.0-browser</TargetFrameworks></PropertyGroup>
            </Project>
            """
        );

        var created = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);
    }

    // Its packages bring native libraries of every platform, which are not assemblies.
    [Test]
    public async Task A_project_with_native_libraries()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var file = solution.PathOf("App", "App.csproj");
        var project = await File.ReadAllTextAsync(file);
        var provider = Repository.Source("Goodb.Provider.Sqlite");

        await File.WriteAllTextAsync(
            file,
            project.Replace(
                "</Project>",
                $"""<ItemGroup><ProjectReference Include="{provider}" /></ItemGroup></Project>""",
                StringComparison.Ordinal
            )
        );

        var created = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);
    }
}
