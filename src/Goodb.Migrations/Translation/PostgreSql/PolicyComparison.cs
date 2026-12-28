using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>
/// The policies of a table as they were and as they are to be (041). PostgreSQL refuses to change the type of a column
/// that a policy reads, so such a policy is dropped before it and made again after, inside the transaction of its
/// migration, which holds the table locked from the first of these statements to the last. A policy that reads no
/// such column, and says what it said, is not touched: PostgreSQL follows a rename by itself. Its comment is written
/// again where what it says takes other names, or its table another one, so that a script still has the policy. So is
/// that of each policy that stays where another comes or goes: a database without it gets it, as row security is about
/// to hold the table with what it has.
/// </summary>
internal static class PolicyComparison
{
    public static void Write(
        PhysicalTable before,
        PhysicalTable after,
        ColumnComparison columns,
        bool isElsewhere,
        OrderedChanges changes
    )
    {
        var was = before.Declared.Policies;
        var will = after.Declared.Policies;
        var retyped = columns.RetypedInDatabase.ToHashSet();

        var pairs = will.Select(x =>
                (Before: was.FirstOrDefault(y => Stays(y, x, columns.Renames, retyped)), After: x)
            )
            .ToList();

        var gone = was.Where(x => pairs.All(y => y.Before != x)).ToList();
        var isRewritten = isElsewhere || gone.Count > 0 || pairs.Any(x => x.Before is null);
        var wasForced = was.Any(x => x.IsForced);
        var willForced = will.Any(x => x.IsForced);

        if (wasForced && !willForced)
        {
            changes.Add(ChangePhase.DroppedPolicies, new UnforceRowSecurity(before.Table));
        }

        foreach (var policy in gone)
        {
            changes.Add(
                ChangePhase.DroppedPolicies,
                new DropPolicy(before.Table, policy.Name, isReplaced: will.Count > 0)
            );
        }

        foreach (var (old, policy) in pairs)
        {
            if (old is null)
            {
                changes.Add(ChangePhase.AddedPolicies, new AddPolicy(after.Table, policy));
            }
            else if (
                isRewritten
                || PostgreSqlRenderer.PolicyComment(old) != PostgreSqlRenderer.PolicyComment(policy)
            )
            {
                changes.Add(
                    ChangePhase.AddedPolicies,
                    new RestatePolicy(new AddPolicy(after.Table, policy), old)
                );
            }
        }

        if (!wasForced && willForced && !pairs.Any(x => x.Before is null && x.After.IsForced))
        {
            changes.Add(ChangePhase.AddedPolicies, new ForceRowSecurity(after.Table));
        }
    }

    // Whether the policy that the database holds is already the one that it is to hold, and may stay while the columns
    // of its table change.
    private static bool Stays(
        PolicyDef was,
        PolicyDef will,
        IReadOnlyDictionary<string, string> renames,
        HashSet<string> retyped
    )
    {
        if (was.Name != will.Name || was.Roles != will.Roles || was.Command != will.Command)
        {
            return false;
        }

        var held = StoredCondition.Of(was);

        return !held.Names.Any(retyped.Contains)
            && held.Renamed(renames) == StoredCondition.Of(will);
    }
}
