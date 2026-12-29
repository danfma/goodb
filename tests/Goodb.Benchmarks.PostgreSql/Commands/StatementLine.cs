using System.Globalization;

namespace Goodb.Benchmarks.PostgreSql.Commands;

/// <summary>A line of the statements and round-trips CSV file.</summary>
internal sealed record StatementLine(
    string Operation,
    string Method,
    string Parameter,
    int Statements,
    int RoundTrips,
    int Resets,
    int PreparedInWarmUp,
    int Prepared
)
{
    public const string Header =
        "Operation,Method,Parameter,Statements,RoundTrips,Resets,PreparedInWarmUp,Prepared\n";

    /// <summary>Enough calls before the counted one that a statement prepared after some uses would show.</summary>
    public const int WarmUpCalls = 8;

    public string ToCsv() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Operation},{Method},{Parameter},{Statements},{RoundTrips},{Resets},{PreparedInWarmUp},{Prepared}"
        );
}
