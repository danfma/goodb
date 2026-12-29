// Comparative ORM benchmark suite over one shared in-memory SQLite database: Goodb vs Dapper.AOT, EF Core and
// NHibernate. BenchmarkSwitcher discovers every [Benchmark] class in this assembly, so
// `dotnet run -c Release --project tests/Goodb.Benchmarks` runs the lot and `-- --filter '<glob>'` selects a subset.
// The CI smoke uses `-- --filter '*' --job dry`.
//
// Before anything is measured, every library is checked to return the same data and to leave the same rows.
using BenchmarkDotNet.Running;
using Goodb.Benchmarks.Reporting;
using Goodb.Benchmarks.Verification;

var isListing = BenchmarkArguments.IsListing(args);

if (!isListing && !await EqualityCheck.PassesAsync(typeof(Program).Assembly))
{
    return 1;
}

if (args is ["check"])
{
    return 0;
}

BenchmarkPool.ApplyDryLimitIfUnset(args);

var summaries = BenchmarkSwitcher
    .FromAssembly(typeof(Program).Assembly)
    .Run(args, ReportConfig.For(args));

// BenchmarkDotNet reports a benchmark that threw as "NA" and still exits with success, which would hide it in CI.
var reports = summaries.SelectMany(x => x.Reports).ToList();

return isListing || (reports.Count > 0 && reports.All(x => x.Success)) ? 0 : 1;
