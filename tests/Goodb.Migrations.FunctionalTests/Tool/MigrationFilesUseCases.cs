namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// The commands, which still work with the JSON artifacts, on a project that the Goodb Migration Language has reached
/// (specs/031, piece E).
/// </summary>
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

    // A snapshot without a table would read as "drop everything".
    [Test]
    public async Task A_project_without_a_table_has_no_schema()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var first = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);

        solution.Write("App/schema/app.goql", OnlyAbstract);
        var second = await solution.GoodbAsync("App", "migration", "create", "--name", "gone");

        await Assert.That(second.ExitCode).IsNotEqualTo(0).Because(second.Transcript);
        await Assert.That(second.Error).Contains("has no Goodb schema").Because(second.Transcript);

        await Assert
            .That(Directory.GetFiles(solution.PathOf("App", "migrations"), "*.json").Length)
            .IsEqualTo(1);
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

        solution.Write("App/migrations/not_numbered.goml", "module planner;\n");

        var build = await ProcessRun.StartAsync(
            "dotnet",
            solution.PathOf("App"),
            ["build", "-nodeReuse:false"]
        );

        await Assert.That(build.ExitCode).IsNotEqualTo(0).Because(build.Transcript);
        await Assert.That(build.Output).Contains("ORM234").Because(build.Transcript);

        var created = await solution.GoodbAsync("App", "migration", "create", "--name", "init");

        await Assert.That(created.ExitCode).IsEqualTo(0).Because(created.Transcript);
    }
}
