using BenchmarkDotNet.Attributes;
using Goodb.Benchmarks.Verification;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>
/// Gives each operation a freshly seeded <see cref="BenchDatabase"/>, and says what the equality check compares: the
/// members of what a read returns (<see cref="Shape"/>), or the rows a write leaves (<see cref="Written"/>).
/// </summary>
public abstract class OperationBenchmark : IVerifiedOperation
{
    private int _sequence;

    protected BenchDatabase Database { get; private set; } = null!;

    /// <summary>Whether the keys a write makes follow a sequence, so that two libraries can be compared.</summary>
    public bool IsVerifying { get; set; }

    public virtual string? Shape => null;

    public virtual string? Written => null;

    public virtual int Variants => 1;

    public virtual void Use(int variant) { }

    [GlobalSetup]
    public virtual async Task SetUpAsync() => Database = await BenchDatabase.CreateAsync();

    [GlobalCleanup]
    public async Task CleanUpAsync() => await Database.DisposeAsync();

    /// <summary>Takes the database back to where it was before a write, and starts the sequences again.</summary>
    public virtual Task RewindAsync()
    {
        _sequence = 0;

        return Task.CompletedTask;
    }

    public Task<string> DumpWrittenAsync() => Database.DumpAsync(Written!);

    /// <summary>The key of a row that a benchmark writes.</summary>
    protected Guid NewId() =>
        IsVerifying ? BenchDatabase.Key($"new-{_sequence++}") : Guid.NewGuid();
}
