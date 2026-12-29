using System.Globalization;
using System.Net;
using Goodb.Benchmarks.PostgreSql.Wire;

namespace Goodb.Benchmarks.PostgreSql.Commands;

/// <summary><c>relay PORT HOST:PORT MILLISECONDS</c>: the delay per round trip, until the process is stopped.</summary>
public static class RelayMode
{
    public static async Task RunAsync(IReadOnlyList<string> arguments)
    {
        if (arguments.Count < 3)
        {
            throw new ArgumentException(
                "Usage: relay <port> <host:port> <milliseconds>",
                nameof(arguments)
            );
        }

        var port = int.Parse(arguments[0], CultureInfo.InvariantCulture);
        var target = arguments[1].Split(':');

        if (target.Length != 2)
        {
            throw new ArgumentException(
                $"Expected 'host:port' target, got '{arguments[1]}'.",
                nameof(arguments)
            );
        }

        var delay = double.Parse(arguments[2], CultureInfo.InvariantCulture);

        if (delay < 0 || double.IsNaN(delay) || double.IsInfinity(delay))
        {
            throw new ArgumentOutOfRangeException(
                nameof(arguments),
                delay,
                "Relay delay in milliseconds must be non-negative."
            );
        }

        using var relay = new Relay(
            port,
            new DnsEndPoint(target[0], int.Parse(target[1], CultureInfo.InvariantCulture)),
            TimeSpan.FromMilliseconds(delay),
            readsProtocol: false
        );

        Console.WriteLine(
            $"Relay on 127.0.0.1:{relay.Port} to {arguments[1]}, {delay} ms per round trip."
        );

        await Task.Delay(Timeout.Infinite);
    }
}
