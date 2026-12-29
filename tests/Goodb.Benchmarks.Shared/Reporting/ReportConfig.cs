using System.Globalization;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using Perfolizer.Horology;
using Perfolizer.Metrology;

namespace Goodb.Benchmarks.Reporting;

/// <summary>What both suites measure with and report.</summary>
public static class ReportConfig
{
    public static IConfig For(IReadOnlyList<string> arguments)
    {
        var config = ManualConfig
            .CreateEmpty()
            .AddLogger(DefaultConfig.Instance.GetLoggers().ToArray())
            .AddColumnProvider(DefaultConfig.Instance.GetColumnProviders().ToArray())
            .AddAnalyser(DefaultConfig.Instance.GetAnalysers().ToArray())
            .AddValidator(DefaultConfig.Instance.GetValidators().ToArray())
            .AddExporter(
                DefaultConfig.Instance.GetExporters().Where(x => x is not CsvExporter).ToArray()
            )
            .AddDiagnoser(MemoryDiagnoser.Default)
            .AddColumn(StatisticColumn.Median)
            // Source-generated benchmarks (Goodb + Dapper.AOT) can take longer than the 120s default on shared runners.
            .WithBuildTimeout(TimeSpan.FromMinutes(10))
            // One unit for every row, so that the documentation site can be built from these files.
            .AddExporter(
                new CsvExporter(
                    CsvSeparator.Comma,
                    new SummaryStyle(
                        cultureInfo: CultureInfo.InvariantCulture,
                        printUnitsInHeader: true,
                        sizeUnit: SizeUnit.B,
                        timeUnit: TimeUnit.Nanosecond,
                        printUnitsInContent: false
                    )
                )
            );

        // A job from the command line is added to the configured ones, so `--job dry` would still measure in full.
        // Round trips dominate, so many short iterations describe the distribution better than a few long ones.
        return BenchmarkArguments.HasJob(arguments)
            ? config
            : config.AddJob(
                Job.Default.WithWarmupCount(4)
                    .WithIterationCount(20)
                    .WithIterationTime(TimeInterval.FromMilliseconds(200))
            );
    }
}
