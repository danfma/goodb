using Goodb.Benchmarks.Verification;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Base class for SQLite read benchmarks verified by canonical output shape.</summary>
public abstract class ReadBenchmarkBase : BenchmarkBase, IReadOperation
{
    public abstract string Shape { get; }
}
