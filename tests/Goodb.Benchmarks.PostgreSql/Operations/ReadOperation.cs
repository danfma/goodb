using Goodb.Benchmarks.Verification;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Base class for PostgreSQL read operations verified by canonical output shape.</summary>
public abstract class ReadOperation : OperationBenchmark, IReadOperation
{
    public abstract string Shape { get; }
}
