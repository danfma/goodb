namespace Goodb.Benchmarks.Verification;

/// <summary>A verified read operation whose returned value is compared by canonical shape.</summary>
public interface IReadOperation : IVerifiedOperation
{
    /// <summary>The members to compare of what the read returns (see <see cref="Canonical"/>).</summary>
    string Shape { get; }
}
