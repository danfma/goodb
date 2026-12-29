using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using Goodb.Benchmarks.PostgreSql.Wire;
using Goodb.Benchmarks.Verification;
using Npgsql;

namespace Goodb.Benchmarks.PostgreSql.Commands;

/// <summary>
/// <c>statements FILE</c>: runs every benchmark method through a relay and writes what it saw of one call, after
/// warm-up calls that open connections and fill caches.
/// </summary>
public static class StatementsMode
{
    public static async Task RunAsync(IReadOnlyList<string> arguments)
    {
        if (arguments.Count < 1)
        {
            throw new ArgumentException("Usage: statements <output-file>", nameof(arguments));
        }

        var previousConnection = Environment.GetEnvironmentVariable(
            BenchDatabase.ConnectionVariable
        );

        var server = new NpgsqlConnectionStringBuilder(BenchDatabase.ConnectionString);
        using var relay = new Relay(0, new DnsEndPoint(server.Host!, server.Port), TimeSpan.Zero);

        var through = new NpgsqlConnectionStringBuilder(server.ConnectionString)
        {
            Host = "127.0.0.1",
            Port = relay.Port,
            SslMode = SslMode.Disable,
        };

        Environment.SetEnvironmentVariable(
            BenchDatabase.ConnectionVariable,
            through.ConnectionString
        );

        try
        {
            var csv = new StringBuilder().AppendLine(StatementLine.Header);

            foreach (var type in BenchmarkCatalog.Operations(typeof(StatementsMode).Assembly))
            {
                foreach (var parameter in BenchmarkCatalog.Parameters(type))
                {
                    await MeasureOperationAsync(type, parameter, relay, csv);
                }
            }

            await File.WriteAllTextAsync(arguments[0], csv.ToString());
            Console.Write(csv);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                BenchDatabase.ConnectionVariable,
                previousConnection
            );
        }
    }

    private static async Task MeasureOperationAsync(
        Type type,
        (PropertyInfo Property, object Value)? parameter,
        Relay relay,
        StringBuilder csv
    )
    {
        var methods = BenchmarkCatalog.Methods(type).ToList();
        var operation = BenchmarkCatalog.Create<IVerifiedOperation>(type, parameter);

        if (operation is IBoundedPoolOperation pooled)
        {
            pooled.LimitPool(methods.Count * (StatementLine.WarmUpCalls + 2));
        }

        await operation.SetUpAsync();

        try
        {
            var parameterText = parameter is { } p
                ? string.Create(CultureInfo.InvariantCulture, $"{p.Property.Name}={p.Value}")
                : string.Empty;

            foreach (var method in methods)
            {
                relay.ResetCounts();

                for (var i = 0; i < StatementLine.WarmUpCalls; i++)
                {
                    await BenchmarkCatalog.InvokeAsync(operation, method);
                }

                var preparedInWarmUp = relay.Prepared;
                relay.ResetCounts();
                await BenchmarkCatalog.InvokeAsync(operation, method);
                await Task.Delay(TimeSpan.FromMilliseconds(100));

                var line = new StatementLine(
                    type.Name,
                    method.Name,
                    parameterText,
                    relay.Statements,
                    relay.RoundTrips,
                    relay.Resets,
                    preparedInWarmUp,
                    relay.Prepared
                );

                csv.AppendLine(line.ToCsv());
            }
        }
        finally
        {
            await operation.CleanUpAsync();
        }
    }
}
