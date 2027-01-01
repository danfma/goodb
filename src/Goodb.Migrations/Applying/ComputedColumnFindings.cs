namespace Goodb.Migrations.Applying;

/// <summary>What a database has of a column that it is to compute and keep (116).</summary>
/// <param name="Table">The table, as the database quotes it.</param>
/// <param name="Column">The column, as the database quotes it.</param>
internal sealed record ComputedColumnFindings(string Table, string Column)
{
    /// <summary>What of it is not as it is declared; empty when it is that column.</summary>
    public IReadOnlyList<string> Differences { get; init; } = [];

    /// <summary>Why its expression was not compared, or null.</summary>
    public string? Unread { get; init; }

    /// <summary>What is said of an expression that was not compared.</summary>
    public string SaidOfExpression(string reason) =>
        $"What the column {Column} of {Table} is computed from was not compared: {reason}";

    /// <summary>What is said of a column that is another.</summary>
    public string SaidOfDifferences =>
        $"The column {Column} of {Table} is not as the migrations have it: {string.Join("; ", Differences)}.";

    public static string NotKept => "it is no column that the database computes and keeps (STORED)";

    public static string OfExpression(string actual, string declared) =>
        $"it is computed as {actual}, and not as {declared}";
}
