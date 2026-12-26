namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>What the commands make of the files of the migrations (specs/031).</summary>
[NotInParallel]
public sealed class MigrationFilesUseCases
{
    private const string OnlyAbstract = """
        module planner;

        abstract entity Task {
          id: Int @primary;
          title: String;
        }
        """;

    // A project whose entities are all gone still has schema files, so everything is kept rather than unknown.
    [Test]
    public async Task A_project_without_a_table_keeps_what_it_had()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var first = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);

        solution.Write("App/schema/app.goql", OnlyAbstract);
        var second = await solution.GoodbAsync("App", "migration", "create", "--name", "gone");

        await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Transcript);

        await Assert
            .That(
                await File.ReadAllTextAsync(solution.PathOf("App", "migrations", "0002_gone.goml"))
            )
            .Contains("keep entity Task;");
    }

    // The errors of the build would stop the commands that resolve them.
    [Test]
    public async Task The_tool_builds_with_the_checks_of_migrations_off()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);

        var targets = Path.Combine(
            Repository.Root,
            "src",
            "Goodb.SourceGeneration",
            "build",
            "Goodb.SourceGeneration.targets"
        );

        solution.Write(
            "Directory.Build.targets",
            $"""<Project><Import Project="{targets}" /></Project>"""
        );

        var created = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);

        solution.Write("App/migrations/0002_later.goml", "module planner;\ntodo;\n");

        var build = await ProcessRun.StartAsync(
            "dotnet",
            solution.PathOf("App"),
            ["build", "-nodeReuse:false"]
        );

        await Assert.That(build.ExitCode).IsNotEqualTo(0).Because(build.Transcript);
        await Assert.That(build.Output).Contains("ORM2").Because(build.Transcript);

        var locked = await solution.GoodbAsync("App", "migration", "status");

        await Assert.That(locked.Error).Contains("ORM234").Because(locked.Transcript);
    }
}
