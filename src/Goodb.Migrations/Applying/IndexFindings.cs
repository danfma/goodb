namespace Goodb.Migrations.Applying;

/// <summary>What a database has of one index of the schema (063).</summary>
/// <param name="Table">The table, as the database quotes it.</param>
/// <param name="Index">The index, as the database quotes it.</param>
internal sealed record IndexFindings(string Table, string Index)
{
    /// <summary>Whether something in the database holds the name of the index.</summary>
    public bool IsNameTaken { get; init; } = true;

    /// <summary>What differs between what is there and the declared index; empty when it is that index.</summary>
    public IReadOnlyList<string> Differences { get; init; } = [];

    /// <summary>
    /// A warning about the predicate of a partial index whose structure matches, or <see langword="null"/>.
    /// </summary>
    public string? ConditionWarning { get; init; }

    public static IndexFindings Missing(string table, string index) =>
        new(table, index) { IsNameTaken = false, Differences = ["there is no such index"] };
}
