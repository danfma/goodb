using System.Diagnostics;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>What a process left behind: its exit code and what it wrote.</summary>
public sealed record ProcessRun(int ExitCode, string Output, string Error)
{
    /// <summary>Both streams, to show in a failed assertion.</summary>
    public string Transcript => $"exit {ExitCode}\n--- stdout\n{Output}\n--- stderr\n{Error}";

    public static async Task<ProcessRun> StartAsync(
        string fileName,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string?>? environment = null,
        Func<Process, CancellationToken, Task>? whileItRuns = null
    )
    {
        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Remove("GOODB_DB");

        foreach (var (name, value) in environment ?? new Dictionary<string, string?>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var error = process.StandardError.ReadToEndAsync(limit.Token);

        if (whileItRuns is not null)
        {
            await whileItRuns(process, limit.Token);
        }

        await process.WaitForExitAsync(limit.Token);

        return new ProcessRun(process.ExitCode, await output, await error);
    }

    /// <summary>Runs a process that the test cannot go on without.</summary>
    public static async Task RequireAsync(
        string fileName,
        string workingDirectory,
        params string[] arguments
    )
    {
        var run = await StartAsync(fileName, workingDirectory, arguments);

        if (run.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{fileName} {string.Join(' ', arguments)}\n{run.Transcript}"
            );
        }
    }
}
