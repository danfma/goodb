namespace Goodb.Benchmarks.Verification;

/// <summary>
/// A class of benchmarks of one operation, one method per library, whose lifecycle the equality check and wire
/// diagnostics can drive.
/// </summary>
public interface IVerifiedOperation
{
    /// <summary>Set while the check runs, so that the keys a write makes are the same for every library.</summary>
    bool IsVerifying { get; set; }

    /// <summary>How many sets of arguments the check runs; the benchmarks measure the first.</summary>
    int Variants { get; }

    void Use(int variant);

    Task SetUpAsync();

    Task CleanUpAsync();

    Task RewindAsync();
}
