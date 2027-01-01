using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// The entities that <c>create</c> cannot write yet (specs/031, "What <c>create</c> writes"). Nothing is written for
/// them, nor for what would not stand without them.
/// </summary>
internal static class BlockedEntities
{
    /// <returns>The blocked entities, and what is which when the modules that cannot move stay.</returns>
    public static (SchemaMatch Match, Blockage Blockage) Of(
        ReplayedSchema replayed,
        SchemaShape project,
        PlanOrder order
    )
    {
        var blockage = new Blockage();
        var match = Matched(blockage.UnmovedModules);

        var before = Matched(project.Modules.Select(x => x.Name).ToHashSet());

        var unmoved = -1;

        // A module that stays keeps its tables, which may keep another from moving.
        while (unmoved < blockage.UnmovedModules.Count)
        {
            unmoved = blockage.UnmovedModules.Count;
            var moving = ModuleMoveOrder.Of(project, match, replayed, blockage.UnmovedModules);
            ModuleMoveRule.Apply(match, before, moving, blockage);
            match = Matched(blockage.UnmovedModules);
        }

        SharedColumnRule.Apply(match, blockage);
        DroppedTargetRule.Apply(match, blockage);
        KeylessTargetRule.Apply(match, replayed, blockage);

        if (order.ExternalKeysWait)
        {
            ReplacedKeyRule.Apply(match, blockage);
        }

        // What one of these blocks holds names and keys, which may block another.
        var known = -1;

        while (known < blockage.Entities.Count)
        {
            known = blockage.Entities.Count;
            SharedTableRule.Apply(match, replayed, blockage);
            HeldNameRule.Apply(match, replayed, blockage);
            WaitingReferenceRule.Apply(match, blockage);
            HeldKeyRule.Apply(match, blockage);
        }

        return (match, blockage);

        SchemaMatch Matched(IReadOnlySet<string> stationary) =>
            SchemaMatch.Between(replayed, project, stationary, order.ExternalReadersWait);
    }
}
