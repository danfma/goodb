// Comparative benchmarks over a real PostgreSQL (feature 017): Goodb vs Dapper, EF Core and plain Npgsql.
// BenchmarkDotNet runs every benchmark in its own process, so the server is started once here and reaches those
// processes through an environment variable. Set that variable to measure against a server of your own.
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using Goodb.Benchmarks.PostgreSql;
using Perfolizer.Horology;
using Testcontainers.PostgreSql;

var isListing = args.Contains("--list");
var hasServer = Environment.GetEnvironmentVariable(BenchDatabase.ConnectionVariable) is not null;
await using var container = isListing || hasServer ? null : await StartServerAsync();

var config = DefaultConfig
    .Instance.AddDiagnoser(MemoryDiagnoser.Default)
    .AddColumn(StatisticColumn.Median);

// A job from the command line is added to the configured ones, so `--job dry` would still measure in full.
if (!args.Contains("--job"))
{
    // Round trips dominate, so many short iterations describe the distribution better than a few long ones.
    config = config.AddJob(
        Job.Default.WithWarmupCount(4)
            .WithIterationCount(20)
            .WithIterationTime(TimeInterval.FromMilliseconds(200))
    );
}

var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);

// BenchmarkDotNet reports a benchmark that threw as "NA" and still exits with success, which would hide it in CI.
var reports = summaries.SelectMany(x => x.Reports).ToList();
return isListing || (reports.Count > 0 && reports.All(x => x.Success)) ? 0 : 1;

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
