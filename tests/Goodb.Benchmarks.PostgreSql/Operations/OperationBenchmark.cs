using BenchmarkDotNet.Attributes;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Gives each operation a freshly seeded <see cref="BenchDatabase"/>.</summary>
public abstract class OperationBenchmark
{
    protected BenchDatabase Database { get; private set; } = null!;

    [GlobalSetup]
    public virtual async Task CreateDatabase() => Database = await BenchDatabase.CreateAsync();

    [GlobalCleanup]
    public async Task DisposeDatabase() => await Database.DisposeAsync();
}
