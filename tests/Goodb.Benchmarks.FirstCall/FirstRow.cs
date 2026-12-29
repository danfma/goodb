using System.Diagnostics;
using System.Globalization;

namespace Goodb.Benchmarks.FirstCall;

/// <summary>
/// What the four programs share: which row they read and what they print once they hold it. The line with the row is
/// what stops the clock of the parent; the memory of the process follows it.
/// </summary>
internal static class FirstRow
{
    public static readonly Guid Id = FirstCallContract.ProductId;

    public static string ConnectionString =>
        Environment.GetEnvironmentVariable(FirstCallContract.ConnectionVariable)
        ?? throw new InvalidOperationException(
            $"{FirstCallContract.ConnectionVariable} is not set."
        );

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
                $"{process.WorkingSet64}{FirstCallContract.MemorySeparator}{process.PeakWorkingSet64}"
            )
        );
    }
}
