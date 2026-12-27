using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Translation;

/// <summary>What keeps the rows of tables apart (041): their policies and session defaults.</summary>
internal static class DeclaredGuards
{
    /// <summary>
    /// Whether a table that stays or is new is to have other policies or session defaults than it had, which only
    /// statements of Goodb's own write. All that a policy says counts: its name, where it holds and its condition; and
    /// so does the column that a session default fills.
    /// </summary>
    public static bool ChangesGuards(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after,
        MemberOrigins origins
    )
    {
        var were = before.ToDictionary(x => x.Id, x => GuardsOf(x).ToList());

        return after.Any(x =>
            !GuardsOf(x).SequenceEqual(were.TryGetValue(x.Id, out var had) ? had : [])
            || ReadsAnotherKey(x, after, origins)
        );
    }

    // The database keeps a policy by the column and not by its name. A column of the key of an owner that another
    // member has taken the name of would still be the one that the policy of its items reads (048).
    private static bool ReadsAnotherKey(
        PhysicalTable table,
        IReadOnlyList<PhysicalTable> tables,
        MemberOrigins origins
    )
    {
        if (table.Declared.Policies is not [{ Condition: OwnerRowExpr owner }, ..])
        {
            return false;
        }

        var owned = tables.First(x => x.Declared.Table == owner.Owner);

        return owner.Columns.Any(key =>
        {
            var member = owned.Columns.First(x => x.Definition.Name == key.Referenced).Member;

            return origins.Before(new MemberKey(owned.EntityId, member)) != member;
        });
    }

    private static IEnumerable<object> GuardsOf(PhysicalTable table)
    {
        foreach (var policy in table.Declared.Policies)
        {
            yield return policy;

            // The policy of the table of a collection names the columns that hold the key of its owner, and says
            // nothing of what they are (048).
            if (policy.Condition is OwnerRowExpr owner)
            {
                foreach (var key in owner.Columns)
                {
                    var column = table
                        .Columns.First(x => x.Definition.Name == key.Column)
                        .Definition;

                    yield return (column.Name, column.DslType, column.ColumnType);
                }
            }
        }

        foreach (var column in table.Columns)
        {
            if (column.Definition.SessionDefault is { } value)
            {
                yield return (column.Definition.Name, value);
            }
        }
    }
}
