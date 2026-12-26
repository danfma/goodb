using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>What is said of a kept reference that cannot come back: its columns go, and how that is written.</summary>
internal static class KeptReferenceAdvice
{
    /// <summary>
    /// Holds the entity back until the reference is dropped. <paramref name="reason"/> follows the name of the member,
    /// up to what has to be done.
    /// </summary>
    public static void BlockUntilDropped(
        this Blockage blockage,
        EntityPair pair,
        KeptColumn column,
        string reason
    )
    {
        var goes =
            column.More.Count == 0
                ? "its column has to go first, with its data."
                : "its columns have to go first, with their data.";

        blockage.Block(pair.QualifiedName, $"`{pair.Name}.{column.Member}` {reason}: {goes}");

        blockage.Block(pair.QualifiedName, $"alter entity {pair.Name} {{ drop {column.Member}; }}");
    }
}
