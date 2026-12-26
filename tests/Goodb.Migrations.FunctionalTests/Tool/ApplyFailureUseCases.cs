namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>What <c>apply</c> prints when a migration fails after others have run.</summary>
[NotInParallel]
public sealed class ApplyFailureUseCases
{
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_failure_comes_with_the_migrations_applied_before_it(string provider)
    {
        using var solution = new UserSolution();

        solution.AddProject(
            "App",
            """
            module shop;

            entity Customer {
              id: Int @primary;
            }
            """
        );

        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.RunAsync("create", "--empty", "--name", "broken");
        run.Write("0002_broken.goml", "sql { INSERT INTO nowhere VALUES (1) }\n");
        await run.RunAsync("lock");

        var failed = await run.GoodbAsync("apply", "--connection", database.ConnectionString);

        await Assert.That(failed.ExitCode).IsEqualTo(1).Because(failed.Transcript);
        await Assert.That(failed.Output).Contains("Applied: 0001_create_shop");
        await Assert.That(failed.Error).Contains("ORM251").And.Contains("0002_broken");
    }
}
