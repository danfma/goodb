using Goodb.Testing.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>`goodb migration` run as a user runs it: a process, a real project and a real database.</summary>
public sealed class SchemaOfTheProjectUseCases
{
    private const string Calendar = """
        module agenda

        entity Event {
          id: Int @primary
          name: String
        }
        """;

    private static readonly string[] BothModules = ["event.id", "event.name"];

    // Feature 060: the tool reads the compiled assembly, whose types are not seen from outside. The program of the
    // project names one as public in a method of its own, which the compiler would refuse.
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_project_with_internal_types_is_read(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, accessibility: "internal");

        solution.Write(
            "App/Seen.cs",
            "internal static class Seen { public static bool IsPublic => typeof(App.Schema.Planner.Task).IsPublic; }"
        );

        solution.Write(
            "App/Program.cs",
            """if (Seen.IsPublic) { throw new InvalidOperationException("the types are public"); }"""
        );

        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await Assert.That(run.Migration("0001_init.goml")).Contains("title: String");
        await run.ApplyAsync();

        var status = await run.StatusAsync();
        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);

        var built = await ProcessRun.StartAsync(
            "dotnet",
            solution.PathOf("App"),
            ["run", "--no-build"]
        );

        await Assert.That(built.ExitCode).IsEqualTo(0).Because(built.Transcript);
    }

    [Test]
    public async Task From_the_first_migration_to_the_second_in_the_folder_of_the_project()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        var run = new ProjectRun(solution, database);

        var none = await run.StatusAsync();
        await Assert.That(none.Output).Contains("State: Drift").Because(none.Transcript);
        await Assert.That(none.Error).Contains("There is no folder of migrations");

        await run.RunAsync("create", "--name", "init");
        await Assert.That(File.Exists(run.PathOfMigration("0001_init.goml"))).IsTrue();
        await run.ApplyAsync();

        var again = await run.RunAsync("create");
        await Assert.That(again.Output).Contains("No schema changes.").Because(again.Transcript);

        run.Schema(UserSolution.TasksWithDone);

        var drift = await run.StatusAsync();
        await Assert.That(drift.Output).Contains("State: Drift").Because(drift.Transcript);
        await Assert.That(drift.Output).Contains("add done: Bool?");

        // Without a database, which is how a build server runs it.
        var checkedDrift = await run.GoodbAsync("status", "--check");
        await Assert.That(checkedDrift.ExitCode).IsEqualTo(1).Because(checkedDrift.Transcript);
        await Assert.That(checkedDrift.Output).Contains("without a connection");

        await run.RunAsync("create", "--name", "done");

        var pending = await run.StatusAsync();
        await Assert.That(pending.Output).Contains("State: Pending").Because(pending.Transcript);
        await Assert.That(pending.Output).Contains("0002_done");

        await Assert.That((await run.RunAsync("status", "--check")).Output).Contains("UpToDate");

        var behind = await run.GoodbAsync("status", "--check", "-c", database.ConnectionString);
        await Assert.That(behind.ExitCode).IsEqualTo(1).Because(behind.Transcript);

        await run.ApplyAsync();
        var current = await run.StatusAsync("--check");
        await Assert.That(current.Output).Contains("State: UpToDate").Because(current.Transcript);
        await Assert.That(current.Output).DoesNotContain("not checked");

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT column_name FROM information_schema.columns WHERE table_name = 'task'"
                )
            )
            .Contains("done");

        run.Edit("0001_init.goml", "create module planner", "create module planner\n// edited");

        var diverged = await run.GoodbAsync("status", "-c", database.ConnectionString);
        await Assert.That(diverged.ExitCode).IsEqualTo(1).Because(diverged.Transcript);
        await Assert.That(diverged.Output).Contains("Diverged").Because(diverged.Transcript);
        await Assert.That(diverged.Error).Contains("ORM240");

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
        var file = solution.PathOf("migrations", "0001_migration_0001.goml");
        await Assert.That(File.Exists(file)).IsTrue().Because(created.Transcript);
        var migration = await File.ReadAllTextAsync(file);
        await Assert.That(migration).Contains("create module agenda");
        await Assert.That(migration).Contains("create module planner");

        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        var applied = await solution.GoodbAsync(
            ".",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );

        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT table_name || '.' || column_name FROM information_schema.columns "
                        + "WHERE table_schema = 'agenda'"
                )
            )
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
    public async Task Apply_builds_a_project_only_when_told_which_and_then_names_the_functions_that_are_missing()
    {
        const string missing = "the database does not have the function";

        using var solution = new UserSolution();
        solution.AddProject(
            "App",
            UserSolution.Tasks + "\nfunction slug(value: String): String = \"public.slug\"\n"
        );
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);

        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "init");

        // In the folder of the project, as a deployment may run.
        var alone = await run.ApplyAsync();
        await Assert.That(alone.Output).Contains("Applied: 0001_init").Because(alone.Transcript);
        await Assert.That(alone.Transcript).DoesNotContain("Building");
        await Assert.That(alone.Transcript).DoesNotContain(missing);

        var named = await run.ApplyAsync("--project", ".");
        await Assert.That(named.Error).Contains(missing).Because(named.Transcript);
        await Assert.That(named.Error).Contains("slug");
    }

    [Test]
    public async Task A_schema_that_comes_in_a_package_is_read_too()
    {
        using var solution = new UserSolution();
        solution.AddProject("Entities", Calendar, executable: false);
        solution.AddProject("App", UserSolution.Tasks);

        // The package does not bring Goodb.Abstractions, an assembly that the library refers to: the app has its own.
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
        // project, because NUGET_PACKAGES wins over nuget.config.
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
            solution.PathOf("App", "migrations", "0001_init.goml")
        );

        await Assert.That(migration).Contains("create module agenda");
        await Assert.That(migration).Contains("create module planner");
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
    // The provider is a project of the repository, and so is Goodb.Abstractions then, which has to be the same one.
    [Test]
    public async Task A_project_with_native_libraries()
    {
        using var solution = new UserSolution();
        var abstractions = Repository.Source("Goodb.Abstractions");
        solution.AddProject("App", UserSolution.Tasks, abstractions: abstractions);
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

        // What it builds of the repository goes to the folder of the test, as the other tests read what is there.
        var created = await ProcessRun.StartAsync(
            "dotnet",
            solution.PathOf("App"),
            [Repository.ToolAssembly, "migration", "create"],
            new Dictionary<string, string?>
            {
                ["UseArtifactsOutput"] = "true",
                ["ArtifactsPath"] = solution.PathOf("artifacts"),
            }
        );

        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);
    }
}
