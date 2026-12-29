namespace Goodb.Benchmarks.FirstCall;

/// <summary>
/// Shared constants between the PostgreSQL benchmark suite and the standalone <c>FirstCall</c> programs.
/// </summary>
public static class FirstCallContract
{
    /// <summary>Environment variable carrying the PostgreSQL connection string.</summary>
    public const string ConnectionVariable = "GOODB_BENCH_POSTGRES";

    /// <summary>Separator between working set and peak working set on the second stdout line.</summary>
    public const char MemorySeparator = '|';

    /// <summary>Seeded key <c>md5('product-0-42')::uuid</c> read by every cold-start binary.</summary>
    public static readonly Guid ProductId = new("a19a4c78-6b6a-5b1e-4a8e-fce3e4aacee8");
}
