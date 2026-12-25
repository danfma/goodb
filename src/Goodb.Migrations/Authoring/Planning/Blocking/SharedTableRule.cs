using System.Linq;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>An entity cannot take the table of one that stays where it is, live or kept.</summary>
internal static class SharedTableRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        // A blocked entity stays where it is, live or kept.
        var left = match
            .GoneEntities.Select(x => (Entity: x, IsKept: false))
            .Concat(match.LeftBehind.Select(x => (Entity: x, IsKept: true)))
            .Concat(
                match
                    .Pairs.Where(x => blockage.Holds(x.QualifiedName))
                    .Select(x => (Entity: x.Source, IsKept: x.IsRestored))
            )
            .ToList();

        var moving = match
            .NewEntities.Concat(
                match.Pairs.Where(x => !x.Source.HasTableOf(x.Target)).Select(x => x.Target)
            )
            .ToList();

        foreach (var entity in moving)
        {
            var others = left.Where(x =>
                x.Entity.QualifiedName != entity.QualifiedName
                && entity.CollidesOnTableWith(x.Entity)
            );

            foreach (var (other, isKept) in others)
            {
                var name =
                    other.Module == entity.Module ? other.Name : other.QualifiedName.ToString();

                blockage.Block(
                    entity.QualifiedName,
                    $"`{entity.Name}` has the table of `{name}`: if it is the same entity, write this instead."
                );

                if (isKept)
                {
                    blockage.Block(entity.QualifiedName, $"restore entity {name};");
                }

                blockage.Block(entity.QualifiedName, $"rename entity {name} to {entity.Name};");
            }
        }
    }
}
