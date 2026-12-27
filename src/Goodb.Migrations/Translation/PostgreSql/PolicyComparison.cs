using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>
/// The policy of a table as it was and as it is to be (041). PostgreSQL refuses to change a column that a policy reads,
/// so a table that changes at all is without its policy while it does, inside the transaction of its migration, which
/// holds the table locked from the first of these statements to the last.
/// </summary>
internal static class PolicyComparison
{
    public static void Write(PhysicalTable before, PhysicalTable after, OrderedChanges changes)
    {
        var was = before.Declared.Policies;
        var will = after.Declared.Policies;

        if ((was.Count == 0 && will.Count == 0) || (was == will && IsSame(before, after)))
        {
            return;
        }

        foreach (var policy in was)
        {
            changes.Add(
                ChangePhase.DroppedPolicies,
                new DropPolicy(before.Table, policy.Name, isReplaced: will.Count > 0)
            );
        }

        foreach (var policy in will)
        {
            changes.Add(ChangePhase.AddedPolicies, new AddPolicy(after.Table, policy));
        }
    }

    private static bool IsSame(PhysicalTable before, PhysicalTable after) =>
        before.Table == after.Table
        && before
            .Columns.Select(x => x.Definition)
            .SequenceEqual(after.Columns.Select(x => x.Definition));
}
