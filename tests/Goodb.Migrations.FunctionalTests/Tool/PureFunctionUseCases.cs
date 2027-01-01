namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Feature 111: what the command line says of a <c>@pure</c> function that PostgreSQL has as <c>VOLATILE</c>, and how
/// <c>status</c> and <c>apply</c> end then.
/// </summary>
public sealed class PureFunctionUseCases
{
    private const string Schema = """
        module shop

        @pure
        function tax(amount: Int): Int = postgres::"shop.tax", sqlite::"abs"

        entity Sale {
          id: Int @primary
          amount: Int
        }
        """;

    private const string Line = "ALTER FUNCTION shop.tax(integer) STABLE;";

    [Test]
    public async Task Status_and_apply_warn_of_a_volatile_one_until_the_line_that_they_give_is_run()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Schema);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await database.ExecuteAsync(
            "CREATE FUNCTION shop.tax(integer) RETURNS integer LANGUAGE sql AS 'SELECT $1'"
        );

        // It is a warning, which '--strict' alone fails for.
        var relaxed = await run.StatusAsync("--check", "--no-build");

        await Assert.That(relaxed.Output).Contains("State: UpToDate");

        await Assert
            .That(relaxed.Error)
            .Contains("warning: 'shop.tax' is declared '@pure'")
            .And.Contains(Line);

        var strict = await run.GoodbAsync(
            "status",
            "--check",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Error).Contains(Line).And.Contains("--strict");

        // 'apply' reads no project that it is not given.
        var alone = await run.ApplyAsync();
        await Assert.That(alone.Transcript).DoesNotContain("@pure");

        var named = await run.ApplyAsync("--project", ".");

        await Assert
            .That(named.Error)
            .Contains("warning: 'shop.tax' is declared '@pure'")
            .And.Contains(Line);

        await database.ExecuteAsync(Line);

        var clean = await run.StatusAsync("--check", "--strict", "--no-build");
        await Assert.That(clean.Error.Trim()).IsEmpty();

        var applied = await run.ApplyAsync("--project", ".");
        await Assert.That(applied.Transcript).DoesNotContain("@pure");
    }

    [Test]
    public async Task Sqlite_is_not_asked()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Schema);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");

        var applied = await run.ApplyAsync("--project", ".");
        await Assert.That(applied.Transcript).DoesNotContain("@pure");

        var status = await run.StatusAsync("--check", "--strict", "--no-build");
        await Assert.That(status.Error.Trim()).IsEmpty();
    }
}
