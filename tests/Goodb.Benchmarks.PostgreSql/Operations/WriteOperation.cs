using Goodb.Benchmarks.Verification;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Base class for PostgreSQL write operations verified by dumping affected table rows.</summary>
public abstract class WriteOperation : OperationBenchmark, IWriteOperation
{
    protected abstract string Written { get; }

    public Task<string> DumpWrittenAsync() => Database.DumpAsync(Written);
}
