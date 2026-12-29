// Comparative benchmarks over a real PostgreSQL: Goodb vs Dapper.AOT, EF Core and NHibernate. BenchmarkDotNet runs
// every benchmark in its own process, so the server is started once here and reaches those processes through an
// environment variable. Set that variable to measure against a server of your own.
//
// Before anything is measured, every library is checked to return the same data and to leave the same rows.
//
// Other modes: `check` (the equality check alone), `relay` (a delay in front of a server), `ping` (`SELECT 1`),
// `statements` (statements and round trips on the wire) and `first-call` (fresh processes, see
// tests/Goodb.Benchmarks.FirstCall). tooling/benchmarks/run-all.sh runs all of it.
using BenchmarkDotNet.Running;
using Goodb.Benchmarks.PostgreSql;
using Goodb.Benchmarks.PostgreSql.Commands;
using Goodb.Benchmarks.PostgreSql.Operations;
using Goodb.Benchmarks.Reporting;
using Goodb.Benchmarks.Verification;
using Testcontainers.PostgreSql;

if (args is ["relay", .. var relayArguments])
{
    await RelayMode.RunAsync(relayArguments);

    return 0;
}

var isListing = args.Contains("--list") || args.Contains("--help") || args.Contains("-h");
var hasServer = Environment.GetEnvironmentVariable(BenchDatabase.ConnectionVariable) is not null;
await using var container = isListing || hasServer ? null : await StartServerAsync();

if (args is ["statements", .. var statementArguments])
{
    await StatementsMode.RunAsync(statementArguments);

    return 0;
}

if (args is ["ping", .. var pingArguments])
{
    await PingMode.RunAsync(pingArguments);

    return 0;
}

if (args is ["first-call", .. var firstCallArguments])
{
    return await FirstCallMode.RunAsync(firstCallArguments);
}

if (!isListing && !await EqualityCheck.PassesAsync(typeof(Program).Assembly))
{
    return 1;
}

if (args is ["check"])
{
    return 0;
}

if (IsDryJob(args) && Environment.GetEnvironmentVariable(DeleteByKey.PoolVariable) is null)
{
    Environment.SetEnvironmentVariable(DeleteByKey.PoolVariable, "64");
}

var config = ReportConfig.For(args);

var summaries = BenchmarkSwitcher
    .FromTypes([.. BenchmarkCatalog.Operations(typeof(Program).Assembly)])
    .Run(args, config);

// BenchmarkDotNet reports a benchmark that threw as "NA" and still exits with success, which would hide it in CI.
var reports = summaries.SelectMany(x => x.Reports).ToList();

return isListing || (reports.Count > 0 && reports.All(x => x.Success)) ? 0 : 1;

static bool IsDryJob(string[] arguments)
{
    for (var i = 0; i < arguments.Length - 1; i++)
    {
        if (
            arguments[i] is "--job" or "-j"
            && string.Equals(arguments[i + 1], "dry", StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }
    }

    return false;
}

static async Task<PostgreSqlContainer> StartServerAsync()
{
    var server = new PostgreSqlBuilder("postgres:17-alpine").Build();
    await server.StartAsync();

    Environment.SetEnvironmentVariable(
        BenchDatabase.ConnectionVariable,
        server.GetConnectionString()
    );

    return server;
}
