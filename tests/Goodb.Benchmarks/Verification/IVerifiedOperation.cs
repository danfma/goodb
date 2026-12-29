namespace Goodb.Benchmarks.Verification;

/// <summary>
/// A class of benchmarks of one operation, one method per library, that the equality check can run: every method must
/// return the same data as the baseline, or leave the same rows behind.
/// </summary>
public interface IVerifiedOperation
{
    /// <summary>Set while the check runs, so that the keys a write makes are the same for every library.</summary>
    bool IsVerifying { get; set; }

    /// <summary>The members to compare of what a read returns (see <see cref="Canonical"/>); null for a write.</summary>
    string? Shape { get; }

    /// <summary>A query of the rows a write changes; null for a read.</summary>
    string? Written { get; }

    /// <summary>How many sets of arguments the check runs; the benchmarks measure the first.</summary>
    int Variants { get; }

    void Use(int variant);

    Task SetUpAsync();

    Task CleanUpAsync();

    Task RewindAsync();

    Task<string> DumpWrittenAsync();
}
