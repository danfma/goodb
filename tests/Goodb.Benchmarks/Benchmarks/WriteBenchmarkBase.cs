using Goodb.Benchmarks.Verification;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Base class for SQLite write benchmarks verified by dumping affected table rows.</summary>
public abstract class WriteBenchmarkBase : BenchmarkBase, IWriteOperation
{
    protected abstract string Written { get; }

    public Task<string> DumpWrittenAsync() => Harness.DumpAsync(Written);
}
