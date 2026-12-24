// BenchmarkDotNet entry point for the comparative ORM suite (feature 008): Goodb vs Dapper, EF Core,
// and Insight.Database over one shared in-memory SQLite database. BenchmarkSwitcher discovers every
// [Benchmark] class in this assembly, so `dotnet run -c Release --project tests/Goodb.Benchmarks` runs
// the lot and `-- --filter '<glob>'` selects a subset. The CI smoke uses `-- --job dry --filter '*'`.
using BenchmarkDotNet.Running;
using Goodb.Benchmarks;

// BenchmarkSwitcher (not BenchmarkRunner) so CLI args work: `--filter '<glob>'` selects a subset and
// `--job dry` runs each benchmark once for the CI smoke. BenchmarkRunner.Run(assembly) ignores args.
var summaries = BenchmarkSwitcher
    .FromAssembly(typeof(Program).Assembly)
    .Run(args, BenchmarkConfig.Create());

// BenchmarkDotNet reports a benchmark that threw as "NA" and still exits with success, which would hide it in CI.
var reports = summaries.SelectMany(x => x.Reports).ToList();
return args.Contains("--list") || (reports.Count > 0 && reports.All(x => x.Success)) ? 0 : 1;
