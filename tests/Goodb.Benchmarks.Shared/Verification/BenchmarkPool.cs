using System.Globalization;
using Goodb.Benchmarks.Reporting;

namespace Goodb.Benchmarks.Verification;

/// <summary>
/// Propagates a smaller delete-pool size to child benchmark processes during <c>--job dry</c> smoke runs.
/// </summary>
public static class BenchmarkPool
{
    public const string PoolVariable = "GOODB_BENCH_DELETE_POOL";
    public const int DryPoolSize = 64;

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
        if (
            BenchmarkArguments.IsDryJob(arguments)
            && Environment.GetEnvironmentVariable(PoolVariable) is null
        )
        {
            Environment.SetEnvironmentVariable(
                PoolVariable,
                DryPoolSize.ToString(CultureInfo.InvariantCulture)
            );
        }
    }
}
