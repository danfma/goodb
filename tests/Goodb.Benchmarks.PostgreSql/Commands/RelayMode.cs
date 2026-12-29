using System.Globalization;
using System.Net;
using Goodb.Benchmarks.PostgreSql.Wire;

namespace Goodb.Benchmarks.PostgreSql.Commands;

/// <summary><c>relay PORT HOST:PORT MILLISECONDS</c>: the delay per round trip, until the process is stopped.</summary>
public static class RelayMode
{
    public static async Task RunAsync(IReadOnlyList<string> arguments)
    {
        var port = int.Parse(arguments[0], CultureInfo.InvariantCulture);
        var target = arguments[1].Split(':');
        var delay = double.Parse(arguments[2], CultureInfo.InvariantCulture);

        using var relay = new Relay(
            port,
            new DnsEndPoint(target[0], int.Parse(target[1], CultureInfo.InvariantCulture)),
            TimeSpan.FromMilliseconds(delay)
        );

        Console.WriteLine(
            $"Relay on 127.0.0.1:{relay.Port} to {arguments[1]}, {delay} ms per round trip."
        );

        await Task.Delay(Timeout.Infinite);
    }
}
