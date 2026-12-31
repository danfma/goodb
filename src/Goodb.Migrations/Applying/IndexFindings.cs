namespace Goodb.Migrations.Applying;

/// <summary>Result of comparing the predicate of a structurally matching partial index.</summary>
internal abstract record IndexConditionComparison
{
    /// <summary>The predicate in the database catalog differs from the declared one.</summary>
    public sealed record Differs(string Actual, string Declared) : IndexConditionComparison;

    /// <summary>The predicate could not be compared.</summary>
    public sealed record NotCompared(string Reason) : IndexConditionComparison;
}

/// <summary>What a database has of one index of the schema (063).</summary>
/// <param name="Table">The table, as the database quotes it.</param>
/// <param name="Index">The index, as the database quotes it.</param>
internal sealed record IndexFindings(string Table, string Index)
{
    /// <summary>What it is, before its name.</summary>
    public SoughtKind Kind { get; init; } = SoughtKind.Index;

    /// <summary>Whether something in the database holds the name of the index.</summary>
    public bool IsNameTaken { get; init; } = true;

    /// <summary>What differs between what is there and the declared index; empty when it is that index.</summary>
    public IReadOnlyList<string> Differences { get; init; } = [];

    /// <summary>
    /// Outcome of comparing the predicate of a partial index whose structure matches, or <see langword="null"/> when
    /// it matches or was not asked to be compared.
    /// </summary>
    public IndexConditionComparison? Condition { get; init; }

    /// <summary>Why the expressions of its key were not compared (101), or null.</summary>
    public string? UnreadKey { get; init; }

    /// <summary>What is said of a key whose expressions were not compared.</summary>
    public string SaidOfKey(string reason) =>
        $"The key of {Kind} {Index} on {Table} was not compared: {reason}";

    /// <summary>What is said of a condition that differs or was not compared.</summary>
    public string SaidOf(IndexConditionComparison comparison) =>
        comparison switch
        {
            IndexConditionComparison.Differs(var actual, var declared) =>
                $"The condition of {Kind} {Index} on {Table} differs from the migrations: "
                    + $"database has {actual}, migrations declare {declared}.",
            IndexConditionComparison.NotCompared(var reason) =>
                $"The condition of {Kind} {Index} on {Table} was not compared: {reason}",
            _ => throw new NotSupportedException(
                $"Unknown index condition comparison: {comparison.GetType().Name}"
            ),
        };

    /// <summary>The same findings, where another condition makes it another rule, as it does of one of periods (108).</summary>
    public IndexFindings WithConditionAsDifference() =>
        Condition is IndexConditionComparison.Differs(var actual, var declared)
            ? this with
            {
                Condition = null,
                Differences =
                [
                    .. Differences,
                    $"its condition is {actual}, and the declared one is {declared}",
                ],
            }
            : this;

    public static IndexFindings Missing(string table, string index) =>
        new(table, index) { IsNameTaken = false, Differences = ["there is no such index"] };
}
