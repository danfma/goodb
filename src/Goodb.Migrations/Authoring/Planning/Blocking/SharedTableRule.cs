using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// No entity or collection can take the name of a table that stays where it is, live or kept. What is suggested then is
/// to be taken as it is written, whatever module the two are in.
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
                && (
                    entity.CollidesOnTableWith(x.Entity)
                    || entity.CollidesOnCollectionTableWith(x.Entity)
                )
            );

            foreach (var (other, isKept) in others)
            {
                BlockAsRename(
                    entity,
                    other,
                    isKept,
                    isKept && StaysKept(other.Module, match, replayed),
                    blockage
                );
            }
        }

        BlockTakenNames(match, left.Select(x => x.Entity).ToList(), blockage);
    }

    // The same entity under another name, as far as its tables say.
    private static void BlockAsRename(
        EntityShape entity,
        EntityShape other,
        bool isKept,
        bool isOfKeptModule,
        Blockage blockage
    )
    {
        var name = NameBeside(entity, other);

        var shared = entity.CollidesOnTableWith(other) ? "the table" : "the table of a collection";

        blockage.Block(
            entity.QualifiedName,
            $"`{entity.Name}` has {shared} of `{name}`: if it is the same entity, write this instead."
        );

        if (isOfKeptModule)
        {
            blockage.BlockOnce(entity.QualifiedName, $"restore module {other.Module};");
        }

        if (isKept)
        {
            blockage.Block(entity.QualifiedName, $"restore entity {name};");
        }

        // Without its module, the new name is one of the module of the old one.
        var renamed = other.Module == entity.Module ? entity.Name : entity.QualifiedName.ToString();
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

    // A module comes back by itself with an entity that the project has in it.
    private static bool StaysKept(string module, SchemaMatch match, ReplayedSchema replayed) =>
        replayed.IsKeptModule(module)
        && !match
            .NewEntities.Concat(match.Pairs.Select(x => x.Target))
            .Any(x => x.Module == module);

    // A table of one kind that takes the name of another, or one that leaves an entity which stays (048).
    private static void BlockTakenNames(
        SchemaMatch match,
        IReadOnlyList<EntityShape> left,
        Blockage blockage
    )
    {
        var held = left.SelectMany(x => x.Tables, (entity, table) => (entity, table))
            .Concat(
                match.Pairs.SelectMany(
                    x => Without(x.Source.CollectionTables, x.Target.CollectionTables),
                    (pair, table) => (entity: pair.Source, table)
                )
            )
            .ToList();

        var taken = match
            .NewEntities.SelectMany(x => x.Tables, (entity, table) => (entity, table))
            .Concat(
                match.Pairs.SelectMany(
                    x => Without(x.Target.Tables, x.Source.Tables),
                    (pair, table) => (entity: pair.Target, table)
                )
            )
            .ToList();

        foreach (var (entity, table) in taken)
        {
            var holders = held.Where(x =>
                x.entity.QualifiedName != entity.QualifiedName
                && Keys(x.table).Intersect(Keys(table)).Any()
            );

            foreach (var (other, _) in holders)
            {
                if (blockage.Holds(entity.QualifiedName))
                {
                    break;
                }

                blockage.Block(
                    entity.QualifiedName,
                    $"`{entity.Name}` takes the name of the table \"{table.Name}\", which `{NameBeside(entity, other)}` still has. "
                        + "Rename or drop it in a migration before this one ('drop' destroys its rows), or take another name."
                );
            }
        }
    }

    private static IEnumerable<TableRef> Without(
        IEnumerable<TableRef> tables,
        IEnumerable<TableRef> others
    ) => tables.Where(x => !others.SelectMany(Keys).Intersect(Keys(x)).Any());

    private static IEnumerable<string> Keys(TableRef table) => TableKeys.Of(table);

    private static string NameBeside(EntityShape entity, EntityShape other) =>
        other.Module == entity.Module ? other.Name : other.QualifiedName.ToString();
}
