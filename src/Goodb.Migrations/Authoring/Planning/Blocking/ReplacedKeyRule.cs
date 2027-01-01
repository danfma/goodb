using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// <c>restore entity</c> brings every reference of the entity over the key that its target has now. One that the project
/// has no more has nothing to do with a key that took other columns meanwhile, which its table does not have.
/// </summary>
internal static class ReplacedKeyRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        foreach (var (pair, column) in Replaced(match))
        {
            blockage.BlockUntilDropped(
                pair,
                column,
                $"leaves, and was kept with the columns of another key than {column.Target!.Name} has now"
            );
        }
    }

    /// <summary>The kept references that the project has no more, and that cannot come back over the key of their target.</summary>
    public static IEnumerable<(EntityPair Pair, KeptColumn Column)> Replaced(SchemaMatch match)
    {
        // As they are when the entity comes back: a key of the project changes after that, and an external one before.
        var given = match
            .Pairs.Select(x => x.Target.Model.IsExternal ? x.Target : x.Source)
            .Concat(match.GoneEntities)
            .Concat(match.LeftBehind)
            .ToDictionary(x => x.QualifiedName);

        return from pair in match.Pairs
            where pair.IsRestored && !pair.IsDeclaredWhole
            from column in pair.Kept!.References
            where column.Target is { Entity: not null }
            let member = pair.Difference.GoneMembers.FirstOrDefault(x => x.Name == column.Member)
            where
                member is not null
                && !ColumnAlteration.Allows(
                    column,
                    member,
                    pair.Source,
                    given.GetValueOrDefault(QualifiedEntityName.Parse(column.Target!.Entity!))
                )
            select (pair, column);
    }
}
