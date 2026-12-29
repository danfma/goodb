using System.Diagnostics;
using System.Globalization;
using System.Text;
using Goodb.Benchmarks.Contracts;

namespace Goodb.Benchmarks.PostgreSql.Commands;

/// <summary>
/// <c>first-call FILE ROUNDS NAME=BINARY ...</c>: measures the time from process start until the first row is read
/// from PostgreSQL, plus working set and peak working set. Verifies that every binary returns the exact same row.
/// </summary>
public static class FirstCallMode
{
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments)
    {
        var file = arguments[0];
        var rounds = int.Parse(arguments[1], CultureInfo.InvariantCulture);

        var binaries = arguments
            .Skip(2)
            .Select(x =>
            {
                var at = x.IndexOf('=', StringComparison.Ordinal);

                return (Name: x[..at], Path: x[(at + 1)..]);
            })
            .ToList();

        await using var database = await BenchDatabase.CreateAsync();

        var results = new List<(string Name, int Round, FirstCall Run)>(rounds * binaries.Count);

        for (var round = 1; round <= rounds; round++)
        {
            foreach (var (name, path) in binaries)
            {
                var run = await StartAsync(path);
                results.Add((name, round, run));
            }
        }

        if (results.Count == 0)
        {
            return 1;
        }

        var expectedRow = results[0].Run.Row;
        var csv = new StringBuilder("Library,Round,Milliseconds,WorkingSet,PeakWorkingSet\n");

        foreach (var (name, round, run) in results)
        {
            if (run.Row != expectedRow)
            {
                Console.Error.WriteLine(
                    $"First-call check failed: {name} returned '{run.Row}', expected '{expectedRow}'."
                );

                return 1;
            }

            csv.AppendLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{name},{round},{run.Milliseconds:0.000},{run.WorkingSet},{run.Peak}"
                )
            );
        }

        await File.WriteAllTextAsync(file, csv.ToString());
        Console.Write(csv);

        return 0;
    }

    private static async Task<FirstCall> StartAsync(string program)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true };
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start)!;

        // The protocol of FirstRow.Print: the row, which stops the clock, then the memory.
        var row = await process.StandardOutput.ReadLineAsync();
        clock.Stop();
        var memory = await process.StandardOutput.ReadLineAsync();
        await process.WaitForExitAsync();

        if (process.ExitCode != 0 || row is null || memory is null)
        {
            throw new InvalidOperationException($"{program} failed with {process.ExitCode}.");
        }

        var bytes = memory.Split(FirstCallContract.MemorySeparator);

        return new FirstCall(
            row,
            clock.Elapsed.TotalMilliseconds,
            long.Parse(bytes[0], CultureInfo.InvariantCulture),
            long.Parse(bytes[1], CultureInfo.InvariantCulture)
        );
    }

    private sealed record FirstCall(string Row, double Milliseconds, long WorkingSet, long Peak);
}
