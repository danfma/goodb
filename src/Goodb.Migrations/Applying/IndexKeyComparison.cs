namespace Goodb.Migrations.Applying;

/// <summary>
/// What differs between the expressions in the key of an index of a database and those of the declared one (101).
/// </summary>
/// <param name="Differences">Each difference, which makes it another index.</param>
/// <param name="Unread">Why they were not compared, or null.</param>
internal sealed record IndexKeyComparison(IReadOnlyList<string> Differences, string? Unread)
{
    public static readonly IndexKeyComparison Same = new([], null);

    public static string Of(string actual, string declared) =>
        $"its key has {actual}, and not {declared}";

    /// <param name="key">What is ordered, as the database writes it.</param>
    /// <param name="actual">The collation of the index; empty for none.</param>
    /// <param name="own">The collation that the key has by itself; empty for none.</param>
    public static string OfCollation(string key, string actual, string own) =>
        $"it orders {key} by {Said(actual)}, and not by {Said(own)}, which that has by itself";

    private static string Said(string collation) =>
        collation.Length == 0 ? "no collation" : $"the collation {collation}";
}
