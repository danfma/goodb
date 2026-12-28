using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the indexes of the schema with those that a database has, and says what differs and what makes it right:
/// the same words for <c>baseline</c>, <c>apply</c> and <c>status</c> (063).
/// </summary>
internal static class IndexReview
{
    /// <param name="catalog">The indexes of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One line for each index that is missing or is another one.</returns>
    public static async ValueTask<IReadOnlyList<string>> OfAsync(
        IIndexLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        CancellationToken cancellationToken
    )
    {
        var translation = source.Sequence.Database.Translation;
        var lines = new List<string>();

        foreach (var table in source.TablesAfter(applied))
        {
            foreach (var index in translation.IndexesKept(table))
            {
                var found = await catalog
                    .LookForAsync(table.Table, index, cancellationToken)
                    .ConfigureAwait(false);

                if (found.Differences.Count > 0)
                {
                    lines.Add(Said(found, translation.Written(table.Table, index)!));
                }
            }
        }

        return lines;
    }

    private static string Said(IndexFindings found, string statement) =>
        $"{found.Table} does not have the index {found.Index} as the migrations have it: "
        + $"{string.Join("; ", found.Differences)}. "
        + (found.IsNameTaken ? "Take away what holds the name, and run: " : "Run: ")
        + $"{statement.TrimEnd(';')};";
}
