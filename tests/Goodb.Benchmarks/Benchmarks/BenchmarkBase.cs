using BenchmarkDotNet.Attributes;
using Goodb.Benchmarks.Infrastructure;
using Goodb.Benchmarks.Verification;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>
/// Shared lifecycle for every SQLite operation benchmark: build one seeded <see cref="SqliteBenchHarness"/> in
/// <c>[GlobalSetup]</c> and dispose it in <c>[GlobalCleanup]</c>. It also declares what the equality check compares.
/// </summary>
public abstract class BenchmarkBase : IVerifiedOperation
{
    private int _sequence;

    protected SqliteBenchHarness Harness { get; private set; } = null!;

    public bool IsVerifying { get; set; }

    public virtual string? Shape => null;

    public virtual string? Written => null;

    public virtual int Variants => 1;

    public virtual void Use(int variant) { }

    [GlobalSetup]
    public virtual async Task SetUpAsync() => Harness = await SqliteBenchHarness.CreateAsync();

    [GlobalCleanup]
    public async Task CleanUpAsync() => await Harness.DisposeAsync();

    public virtual Task RewindAsync()
    {
        _sequence = 0;

        return Task.CompletedTask;
    }

    public Task<string> DumpWrittenAsync() => Harness.DumpAsync(Written!);

    /// <summary>The key of a row that a benchmark writes.</summary>
    protected Guid NewId() =>
        IsVerifying ? new Guid(++_sequence, 2, 2, 0, 0, 0, 0, 0, 0, 0, 2) : Guid.NewGuid();
}
