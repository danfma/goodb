namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>ORM150 (003 FR-017, 114), said of a query, of a query in parentheses and of a write in the same words.</summary>
internal static class LoneOptionalMember
{
    /// <param name="location">What is told of.</param>
    /// <param name="unit">What gives it, as <c>Query 'nicknames'</c>.</param>
    /// <param name="clause"><c>select one</c> or <c>returning one</c>.</param>
    /// <param name="value">What is given alone, as it is written.</param>
    public static DiagnosticInfo At(
        LocationInfo? location,
        string unit,
        string clause,
        string value
    ) =>
        new(
            DiagnosticDescriptors.NullOfTwoMeanings,
            location,
            new EquatableArray<string>([unit, clause, value])
        );
}
