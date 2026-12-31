using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Says what differs between an index of the schema and one that a database has (063). It compares what the catalog
/// says: the condition is text that the database rewrites, so only whether there is one is compared, and no difference
/// is found in an index that Goodb made itself.
/// </summary>
internal static class IndexAgreement
{
    /// <param name="declared">The index of the schema.</param>
    /// <param name="found">The one of its name on its table.</param>
    /// <param name="method">The method that the declaration gives it, or null where the database has one alone.</param>
    /// <param name="named">A name as the database holds it.</param>
    /// <param name="names">How the database compares names.</param>
    public static IReadOnlyList<string> Differences(
        IndexDef declared,
        FoundIndex found,
        string? method,
        Func<string, string> named,
        IEqualityComparer<string> names
    )
    {
        var differences = new List<string>();

        var key = declared
            .Columns.Select(x =>
                x.Column is { } column
                    ? KeyColumn.From(named(column), x.Descending)
                    : KeyColumn.OfExpression(x.Descending) with
                    {
                        Expression = x.Expression!.Written,
                    }
            )
            .ToList();

        var included = declared.Include.Select(named).ToList();

        if (found.IsUnique != declared.IsUnique)
        {
            differences.Add(
                found.IsUnique
                    ? "it is unique, and the declared one is not"
                    : "it is not unique, and the declared one is"
            );
        }

        if (method is not null && found.Method != method)
        {
            differences.Add($"its method is {found.Method}, and not {method}");
        }

        var isSameKey =
            found.Key.Count == key.Count
            && found.Key.Zip(key).All(x => x.First.IsSameAs(x.Second, names));

        if (!isSameKey)
        {
            differences.Add($"its key is ({Listed(found.Key)}), and not ({Listed(key)})");
        }

        differences.AddRange(
            found
                .Key.Where(x => x is { Name: not null, Collation: not null })
                .Select(x =>
                    $"it orders {x.Name} by the collation {x.Collation}, which is not that of the column"
                )
        );

        if (!found.Included.ToHashSet(names).SetEquals(included))
        {
            differences.Add(
                $"it includes ({Listed(found.Included)}), and not ({Listed(included)})"
            );
        }

        if (found.HasCondition != declared.Condition is not null)
        {
            differences.Add(
                found.HasCondition
                    ? "it has a condition, and the declared one takes every row"
                    : "it has no condition, and the declared one has"
            );
        }

        if (found.IsNullsNotDistinct)
        {
            differences.Add("it is NULLS NOT DISTINCT, and the declared one is not");
        }

        if (!found.IsValid)
        {
            differences.Add(
                "it is not valid, as a 'CREATE INDEX CONCURRENTLY' that failed leaves one"
            );
        }

        if (differences.Count > 0 && found.HasCondition && declared.Condition is not null)
        {
            differences.Add("the conditions were not compared");
        }

        return differences;
    }

    private static string Listed<T>(IEnumerable<T> columns) => string.Join(", ", columns);
}
