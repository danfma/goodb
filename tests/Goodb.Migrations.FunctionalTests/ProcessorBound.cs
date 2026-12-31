using TUnit.Core.Interfaces;

[assembly: ParallelLimiter<Goodb.Migrations.FunctionalTests.ProcessorBound>]

namespace Goodb.Migrations.FunctionalTests;

/// <summary>
/// As many tests at once as there are processors: almost all the time of a test is that of a build or of the tool, which
/// keep a processor busy, and the larger number that TUnit runs by default takes longer.
/// </summary>
public sealed class ProcessorBound : IParallelLimit
{
    public int Limit => Environment.ProcessorCount;
}
