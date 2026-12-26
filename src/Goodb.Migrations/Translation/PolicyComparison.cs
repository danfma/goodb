using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The policy of a table as it was and as it is to be (041). PostgreSQL refuses to change a column that a policy reads,
/// so a table that changes at all is without its policy while it does, inside the transaction of its migration, which
/// holds the table locked from the first of these statements to the last.
/// </summary>
internal static class PolicyComparison
{
    public static void Write(PhysicalTable before, PhysicalTable after, OrderedChanges changes)
    {
        var was = before.Declared.Policy;
        var will = after.Declared.Policy;

        if ((was is null && will is null) || (was == will && IsSame(before, after)))
        {
            return;
        }

        if (was is not null)
        {
            changes.Add(
                ChangePhase.DroppedPolicies,
                new DropPolicy(before.Table, was.Name, isReplaced: will is not null)
            );
        }

        if (will is not null)
        {
            changes.Add(ChangePhase.AddedPolicies, new AddPolicy(after.Table, will));
        }
    }

    /// <summary>
    /// Whether a table that stays or is new is to have other policies or session defaults than it had, which only
    /// statements of Goodb's own write.
    /// </summary>
    public static bool ChangesGuards(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var were = before.ToDictionary(x => x.Id, x => GuardsOf(x).ToList());

        return after.Any(x =>
            !GuardsOf(x).SequenceEqual(were.TryGetValue(x.Id, out var had) ? had : [])
        );
    }

    private static IEnumerable<object> GuardsOf(PhysicalTable table)
    {
        if (table.Declared.Policy is { } policy)
        {
            yield return PostgreSqlRenderer.PolicyComment(policy);
        }

        foreach (var column in table.Columns)
        {
            if (column.Definition.SessionDefault is { } value)
            {
                yield return value;
            }
        }
    }

    private static bool IsSame(PhysicalTable before, PhysicalTable after) =>
        before.Table == after.Table
        && before
            .Columns.Select(x => x.Definition)
            .SequenceEqual(after.Columns.Select(x => x.Definition));
}
