namespace Goodb.Benchmarks.Verification;

/// <summary>
/// A write benchmark that consumes rows from a pre-seeded pool and can shrink that pool for verification or wire
/// diagnostics.
/// </summary>
public interface IBoundedPoolOperation
{
    void LimitPool(int count);
}
