using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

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
    /// <param name="renderer">How the database writes the key.</param>
    public static IReadOnlyList<string> Differences(
        IndexDef declared,
        FoundIndex found,
        string? method,
        Func<string, string> named,
        IEqualityComparer<string> names,
        SqlDialectRendererBase renderer
    )
    {
        var differences = new List<string>();

        var key = declared
            .Columns.SelectMany(x =>
                renderer
                    .IndexKeyParts(x)
                    .Select(y =>
                        y.Column is { } column
                            ? KeyColumn.From(named(column), y.Descending)
                            : KeyColumn.OfExpression(y.Descending) with
                            {
                                Expression = y.Shown,
                            }
                    )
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

        // Where the database has no such word the key says it.
        if (renderer.SaysSameNulls && found.IsNullsNotDistinct != declared.AreNullsSame)
        {
            differences.Add(
                found.IsNullsNotDistinct
                    ? "it is NULLS NOT DISTINCT, and the declared one is not"
                    : "it is not NULLS NOT DISTINCT, and the declared one is"
            );
        }

        // No declaration says that it is, and 'on conflict' does not take such an index.
        if (found.IsDeferrable)
        {
            differences.Add("it is deferrable, and the declared one is not");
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
