using System.Linq;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// What stays live as it is goes on referring to the key that its target has: that key cannot change under it.
/// </summary>
internal static class HeldKeyRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        var unchanged = match
            .Pairs.Where(x => blockage.Holds(x.QualifiedName) && !x.IsRestored)
            .Select(x => x.Source)
            .Concat(match.GoneEntities.Except(KeepOrder.Of(match, blockage)))
            .ToList();

        foreach (var pair in match.Pairs.Where(x => x.HasAnotherKey))
        {
            var referrer = unchanged.FirstOrDefault(x =>
                x.Module == pair.Module && x.Members.Any(y => y.IsReference && y.Type == pair.Name)
            );

            if (referrer is not null && !blockage.Holds(pair.QualifiedName))
            {
                blockage.Block(
                    pair.QualifiedName,
                    $"The key of `{pair.Name}` waits for `{referrer.Name}`, which refers to it and is not written yet."
                );
            }
        }
    }
}
