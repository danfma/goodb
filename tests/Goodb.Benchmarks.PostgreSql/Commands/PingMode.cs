using System.Diagnostics;
using System.Globalization;
using Npgsql;

namespace Goodb.Benchmarks.PostgreSql.Commands;

/// <summary>
/// <c>ping COUNT</c>: the median and the 99th percentile of <c>SELECT 1</c> on one open connection, which is how the
/// delay of the relay is checked.
/// </summary>
public static class PingMode
{
    public static async Task RunAsync(IReadOnlyList<string> arguments)
    {
        if (arguments.Count < 1)
        {
            throw new ArgumentException("Usage: ping <count>", nameof(arguments));
        }

        var count = int.Parse(arguments[0], CultureInfo.InvariantCulture);

        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(arguments),
                count,
                "Ping count must be greater than zero."
            );
        }

        await using var connection = new NpgsqlConnection(BenchDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        var times = new double[count];

        for (var i = -100; i < count; i++)
        {
            var start = Stopwatch.GetTimestamp();
            await command.ExecuteScalarAsync();

            if (i >= 0)
            {
                times[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            }
        }

        Array.Sort(times);

        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"SELECT 1: median {times[count / 2]:0} us, p99 {times[count * 99 / 100]:0} us, {count} calls"
            )
        );
    }
}
