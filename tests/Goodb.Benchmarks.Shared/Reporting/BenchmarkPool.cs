using System.Globalization;

namespace Goodb.Benchmarks.Reporting;

/// <summary>
/// Propagates dry-run mode and an optional smaller delete-pool size to child benchmark processes.
/// </summary>
public static class BenchmarkPool
{
    public const string PoolVariable = "GOODB_BENCH_DELETE_POOL";
    public const string DryModeVariable = "GOODB_BENCH_DRY";
    public const int DryPoolSize = 64;

    public static bool IsDryMode() =>
        string.Equals(
            Environment.GetEnvironmentVariable(DryModeVariable),
            "1",
            StringComparison.Ordinal
        );

    public static int? ConfiguredSize() =>
        int.TryParse(
            Environment.GetEnvironmentVariable(PoolVariable),
            CultureInfo.InvariantCulture,
            out var configured
        )
            ? configured
            : null;

    public static void ApplyDryLimitIfUnset(IReadOnlyList<string> arguments)
    {
        if (!BenchmarkArguments.IsDryJob(arguments))
        {
            return;
        }

        Environment.SetEnvironmentVariable(DryModeVariable, "1");

        if (Environment.GetEnvironmentVariable(PoolVariable) is null)
        {
            Environment.SetEnvironmentVariable(
                PoolVariable,
                DryPoolSize.ToString(CultureInfo.InvariantCulture)
            );
        }
    }
}
