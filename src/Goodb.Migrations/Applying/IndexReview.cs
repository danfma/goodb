using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the indexes of the schema with those that a database has, and says what differs and what makes it right:
/// the same words for <c>baseline</c>, <c>apply</c> and <c>status</c> (063).
/// </summary>
internal sealed record IndexReview(IReadOnlyList<string> Differing, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<string> Notes => [.. Differing, .. Warnings];

    /// <param name="catalog">The indexes of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="compareConditions">Whether to compare predicates of matching partial indexes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<IndexReview> OfAsync(
        IIndexLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        bool compareConditions,
        CancellationToken cancellationToken
    )
    {
        var translation = source.Sequence.Database.Translation;
        var differing = new List<string>();
        var warnings = new List<string>();

        foreach (var table in source.TablesAfter(applied))
        {
            foreach (var index in translation.IndexesKept(table))
            {
                var found = await catalog
                    .LookForAsync(table.Table, index, cancellationToken, compareConditions)
                    .ConfigureAwait(false);

                if (found.Differences.Count > 0)
                {
                    differing.Add(Said(found, translation.Written(table.Table, index)!));
                }
                else if (found.Condition is { } condition)
                {
                    warnings.Add(ConditionWarning(found, condition));
                }
            }
        }

        return new IndexReview(differing, warnings);
    }

    /// <summary>What is said of a condition that differs or was not compared.</summary>
    public static string ConditionWarning(
        IndexFindings found,
        IndexConditionComparison comparison
    ) =>
        comparison switch
        {
            IndexConditionComparison.Differs(var actual, var declared) =>
                $"The condition of index {found.Index} on {found.Table} differs from the migrations: "
                    + $"database has {actual}, migrations declare {declared}.",
            IndexConditionComparison.NotCompared(null) =>
                $"The condition of index {found.Index} on {found.Table} was not compared.",
            IndexConditionComparison.NotCompared(var reason) =>
                $"The condition of index {found.Index} on {found.Table} was not compared: {reason}",
            _ => throw new NotSupportedException(
                $"Unknown index condition comparison: {comparison.GetType().Name}"
            ),
        };

    private static string Said(IndexFindings found, string statement) =>
        $"{found.Table} does not have the index {found.Index} as the migrations have it: "
        + $"{string.Join("; ", found.Differences)}. "
        + (found.IsNameTaken ? "Take away what holds the name, and run: " : "Run: ")
        + $"{statement.TrimEnd(';')};";
}
