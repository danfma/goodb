using System.Diagnostics;
using System.Globalization;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>The commands that build a project stop the build when they are interrupted.</summary>
[NotInParallel]
public sealed class InterruptedBuildUseCases
{
    // The signal goes to the tool alone, as from a supervisor; a terminal sends it to the build too.
    [Test]
    [Arguments("create")]
    [Arguments("status")]
    public async Task An_interruption_of_the_tool_stops_the_build(string command)
    {
        Skip.When(OperatingSystem.IsWindows(), "Windows has no signals.");

        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);

        // A build that says which process it waits for, and would wait for longer than the test.
        solution.Write(
            "App/Directory.Build.targets",
            """
            <Project>
              <Target Name="Wait" BeforeTargets="CoreCompile">
                <Exec Command="echo $$ &gt; waiting.tmp; mv waiting.tmp waiting; exec sleep 120" />
              </Target>
            </Project>
            """
        );

        var waiting = solution.PathOf("App", "waiting");

        var run = await ProcessRun.StartAsync(
            "dotnet",
            solution.PathOf("App"),
            [Repository.ToolAssembly, "migration", command],
            whileItRuns: async (tool, limit) =>
            {
                while (!File.Exists(waiting) && !tool.HasExited)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50), limit);
                }

                // One that ended by itself says why in what it wrote.
                if (!tool.HasExited)
                {
                    await ProcessRun.RequireAsync("kill", solution.Root, "-INT", $"{tool.Id}");
                }
            }
        );

        await Assert.That(run.ExitCode).IsEqualTo(130).Because(run.Transcript);
        await Assert.That(run.Error).Contains("Cancelled.");
        await Assert.That(Directory.Exists(solution.PathOf("App", "migrations"))).IsFalse();

        var build = int.Parse(await File.ReadAllTextAsync(waiting), CultureInfo.InvariantCulture);

        await Assert.That(await IsGoneAsync(build)).IsTrue();
    }

    // The system may take a moment to remove a process that was killed.
    private static async Task<bool> IsGoneAsync(int id)
    {
        var elapsed = Stopwatch.StartNew();

        while (Process.GetProcesses().Any(x => x.Id == id))
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(10))
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        return true;
    }
}
