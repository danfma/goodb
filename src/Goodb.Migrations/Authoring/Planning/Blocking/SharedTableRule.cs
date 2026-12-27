using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// An entity cannot take the table of one that stays where it is, live or kept. What is suggested then is to be taken as
/// it is written, whatever module the two are in.
/// </summary>
internal static class SharedTableRule
{
    public static void Apply(SchemaMatch match, ReplayedSchema replayed, Blockage blockage)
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
                var isOfTheModule = other.Module == entity.Module;
                var name = isOfTheModule ? other.Name : other.QualifiedName.ToString();

                blockage.Block(
                    entity.QualifiedName,
                    $"`{entity.Name}` has the table of `{name}`: if it is the same entity, write this instead."
                );

                if (isKept && StaysKept(other.Module, match, replayed))
                {
                    blockage.BlockOnce(entity.QualifiedName, $"restore module {other.Module};");
                }

                if (isKept)
                {
                    blockage.Block(entity.QualifiedName, $"restore entity {name};");
                }

                // Without its module, the new name is one of the module of the old one.
                var renamed = isOfTheModule ? entity.Name : entity.QualifiedName.ToString();
                blockage.Block(entity.QualifiedName, $"rename entity {name} to {renamed};");

                // The next 'create' declares an external one whole, its table with it.
                if (
                    !other.Model.IsExternal
                    && DeclarationText.Table(entity.Model) != DeclarationText.Table(other.Model)
                )
                {
                    blockage.Block(
                        entity.QualifiedName,
                        DeclarationText.Retabling(entity.Model, entity.Name)
                    );
                }
            }
        }
    }

    // A module comes back by itself with an entity that the project has in it.
    private static bool StaysKept(string module, SchemaMatch match, ReplayedSchema replayed) =>
        replayed.IsKeptModule(module)
        && !match
            .NewEntities.Concat(match.Pairs.Select(x => x.Target))
            .Any(x => x.Module == module);
}
