using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>What a database has of the foreign key delete rules of one table (084).</summary>
/// <param name="Table">The table, as a message names it.</param>
/// <param name="Mismatched">
/// Foreign keys where the schema declares a delete rule (<c>@when_deleted</c> or a collection table cascade) and
/// the database has another rule or lacks the foreign key.
/// </param>
/// <param name="Warnings">
/// Foreign keys where the schema declares no delete rule and the database has a non-default one (remark only, never
/// a failure).
/// </param>
internal sealed record ForeignKeyFindings(
    string Table,
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
);

/// <summary>
/// Compares the foreign key delete rules of the applied migrations with those in the database (084).
/// </summary>
internal sealed record ForeignKeyReview(
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
)
{
    public static ForeignKeyReview Empty { get; } = new([], []);

    public IReadOnlyList<string> Notes => [.. Mismatched, .. Warnings];

    public static async ValueTask<ForeignKeyReview> OfAsync(
        ITableLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        CancellationToken cancellationToken
    )
    {
        var mismatched = new List<string>();
        var warnings = new List<string>();

        foreach (var table in source.TablesAfter(applied).Where(x => x.ForeignKeys.Count > 0))
        {
            var found = await catalog
                .ForeignKeysOfAsync(table, cancellationToken)
                .ConfigureAwait(false);

            mismatched.AddRange(found.Mismatched);
            warnings.AddRange(found.Warnings);
        }

        return new ForeignKeyReview(mismatched, warnings);
    }

    /// <summary>The SQL delete rule clause expected for <paramref name="key"/>.</summary>
    public static string ExpectedAction(ForeignKeyDef key) =>
        key.DeleteRule switch
        {
            ForeignKeyDeleteRule.Delete => "ON DELETE CASCADE",
            ForeignKeyDeleteRule.Null when key.SetNullColumns.Count > 0 =>
                $"ON DELETE SET NULL ({string.Join(", ", key.SetNullColumns)})",
            ForeignKeyDeleteRule.Null => "ON DELETE SET NULL",
            _ => "ON DELETE NO ACTION",
        };

    /// <summary>The SQL delete rule clause read from the database.</summary>
    public static string ActualAction(string action, IReadOnlyList<string> setNullColumns) =>
        action == "SET NULL" && setNullColumns.Count > 0
            ? $"ON DELETE SET NULL ({string.Join(", ", setNullColumns)})"
            : $"ON DELETE {action}";

    /// <summary>Whether the database rule matches what <paramref name="expected"/> declares.</summary>
    public static bool RuleMatches(
        ForeignKeyDef expected,
        string actualAction,
        IReadOnlyList<string> actualSetNullColumns,
        IEqualityComparer<string> columnComparer
    )
    {
        var expectedAction = expected.DeleteRule switch
        {
            ForeignKeyDeleteRule.Delete => "CASCADE",
            ForeignKeyDeleteRule.Null => "SET NULL",
            _ => "NO ACTION",
        };

        if (!string.Equals(actualAction, expectedAction, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (expected.DeleteRule != ForeignKeyDeleteRule.Null)
        {
            return true;
        }

        return expected.SetNullColumns.Count == actualSetNullColumns.Count
            && expected.SetNullColumns.ToHashSet(columnComparer).SetEquals(actualSetNullColumns);
    }

    /// <summary>Whether two foreign keys link the same column pairs (regardless of pair order).</summary>
    public static bool ColumnsMatch(
        IReadOnlyList<ForeignKeyColumn> expected,
        IReadOnlyList<ForeignKeyColumn> actual,
        IEqualityComparer<string> comparer
    )
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }

        var remaining = actual.ToList();

        foreach (var pair in expected)
        {
            var index = remaining.FindIndex(x =>
                comparer.Equals(x.Column, pair.Column)
                && comparer.Equals(x.Referenced, pair.Referenced)
            );

            if (index < 0)
            {
                return false;
            }

            remaining.RemoveAt(index);
        }

        return true;
    }
}
