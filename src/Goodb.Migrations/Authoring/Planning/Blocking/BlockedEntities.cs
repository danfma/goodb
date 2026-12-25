namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// The entities that <c>create</c> cannot write yet (specs/031, "What <c>create</c> writes"). Nothing is written for
/// them, nor for what would not stand without them.
/// </summary>
internal static class BlockedEntities
{
    public static Blockage Of(SchemaMatch match, ReplayedSchema replayed)
    {
        var blockage = new Blockage();
        ModuleMoveRule.Apply(match, blockage);
        SharedColumnRule.Apply(match, blockage);
        DroppedTargetRule.Apply(match, blockage);
        KeylessTargetRule.Apply(match, replayed, blockage);

        // What one of these blocks holds names and keys, which may block another.
        var known = -1;

        while (known < blockage.Entities.Count)
        {
            known = blockage.Entities.Count;
            SharedTableRule.Apply(match, blockage);
            HeldNameRule.Apply(match, replayed, blockage);
            WaitingReferenceRule.Apply(match, blockage);
            HeldKeyRule.Apply(match, blockage);
        }

        return blockage;
    }
}
