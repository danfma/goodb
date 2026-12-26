using System.Diagnostics;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>What the commands that reach a database do with <c>--history-schema</c> and with an interruption.</summary>
[NotInParallel]
public sealed class DeploymentOptionUseCases
{
    private const string Shop = """
        module shop;

        entity Customer {
          id: Int @primary;
        }
        """;

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task The_history_is_kept_under_the_schema_that_is_named(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.ApplyAsync("--history-schema", "other");

        var there = await run.StatusAsync("--history-schema", "other");
        var elsewhere = await run.StatusAsync();

        await Assert.That(there.Output).Contains("State: UpToDate").Because(there.Transcript);

        await Assert
            .That(elsewhere.Output)
            .Contains("State: Pending")
            .Because(elsewhere.Transcript);
    }

    [Test]
    public async Task An_interrupted_apply_ends_with_130()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.RunAsync("create", "--empty", "--name", "slow");
        run.Write("0002_slow.goml", "sql { SELECT pg_sleep(120) }\n");
        await run.RunAsync("lock");

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = solution.PathOf("App"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        var arguments = new[]
        {
            Repository.ToolAssembly,
            "migration",
            "apply",
            "--connection",
            database.ConnectionString,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);

        while (
            (
                await database.RowsAsync(
                    "SELECT count(*) FROM pg_stat_activity WHERE state = 'active' "
                        + "AND query LIKE '%pg_sleep(120)%' AND pid <> pg_backend_pid()"
                )
            ).Single() == "0"
        )
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), limit.Token);
        }

        await ProcessRun.RequireAsync(
            "kill",
            solution.Root,
            "-INT",
            process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );

        await process.WaitForExitAsync(limit.Token);

        await Assert.That(process.ExitCode).IsEqualTo(130).Because(await output + await error);
    }
}
