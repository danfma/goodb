using System.Diagnostics;
using System.Globalization;

/// <summary>
/// What the four programs share: which row they read and what they print once they hold it. The line with the row is
/// what stops the clock of the parent; the memory of the process follows it.
/// </summary>
internal static class FirstRow
{
    // md5('product-0-42'), a row that the benchmarks seed.
    public static readonly Guid Id = new("a19a4c78-6b6a-5b1e-4a8e-fce3e4aacee8");

    public static string ConnectionString =>
        Environment.GetEnvironmentVariable("GOODB_BENCH_POSTGRES")
        ?? throw new InvalidOperationException("GOODB_BENCH_POSTGRES is not set.");

    public static void Print(Guid id, string name, string category, decimal price, int quantity)
    {
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{id} {name} {category} {price:0.00} {quantity}"
            )
        );

        using var process = Process.GetCurrentProcess();

        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{process.WorkingSet64}|{process.PeakWorkingSet64}"
            )
        );
    }
}
