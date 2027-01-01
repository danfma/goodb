using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A build is a cold process (issue 202): the generator runs there as the code of the first tier, whose frames are up to
/// ten times those of the optimised code. The other tests of this project warm it up, so the limits of nesting are held
/// here in a process of its own, where no method leaves the first tier.
/// <para>
/// A method that was called some thirty times is compiled again with counters, before it is optimised (issue 392). Those
/// frames are the largest of all, and a build reaches them for the methods it asks most, so the limits are held there too.
/// </para>
/// </summary>
[NotInParallel]
public sealed class ColdNestingLimitTests
{
    [Test]
    [Arguments(nameof(NestingLimitTests), false)]
    [Arguments(nameof(NestingLimitTests), true)]
    [Arguments(nameof(SubqueryNestingLimitTests), false)]
    [Arguments(nameof(SubqueryNestingLimitTests), true)]
    public async Task What_is_nested_fits_in_the_stack_of_a_cold_compiler(
        string tests,
        bool hasCounters
    )
    {
        var (exitCode, transcript) = await RunColdAsync(tests, hasCounters);

        await Assert.That(exitCode).IsEqualTo(0).Because(transcript);
    }

    // No test at all is an exit code of its own, so a class that is renamed does not pass.
    private static async Task<(int ExitCode, string Transcript)> RunColdAsync(
        string tests,
        bool hasCounters
    )
    {
        var start = new ProcessStartInfo(
            "dotnet",
            [
                typeof(ColdNestingLimitTests).Assembly.Location,
                "--treenode-filter",
                $"/*/*/{tests}/*",
                "--no-progress",
                "--no-ansi",
            ]
        )
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        start.Environment["DOTNET_TieredCompilation"] = "1";
        // Calls are not counted, so nothing is compiled again: every frame is as large as in the first call.
        start.Environment["DOTNET_TC_CallCounting"] = "0";
        // The counters are in the code of the first call, instead of that of the thirtieth.
        start.Environment["DOTNET_TieredPGO"] = "1";
        start.Environment["DOTNET_TieredPGO_InstrumentOnlyHotCode"] = hasCounters ? "0" : "1";

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));

        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);

            await process.WaitForExitAsync(limit.Token);

            return (process.ExitCode, Beginning(await error) + Environment.NewLine + await output);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    // A stack overflow writes the frames that repeat first, and then every other one.
    private static string Beginning(string error) =>
        string.Join(Environment.NewLine, error.Split('\n').Take(40));
}
