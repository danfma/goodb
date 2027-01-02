using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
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
            blockage.BlockOnce(entity.QualifiedName, $"restore module {other.Module}");
        }

        if (isKept)
        {
            blockage.Block(entity.QualifiedName, $"restore entity {name}");
        }

        // Without its module, the new name is one of the module of the old one.
        var renamed = other.Module == entity.Module ? entity.Name : entity.QualifiedName.ToString();
        blockage.Block(entity.QualifiedName, $"rename entity {name} to {renamed}");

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
                    x => x.Target.Without(x.Source.CollectionTables, x.Target.CollectionTables),
                    (pair, table) => (entity: pair.Source, table)
                )
            )
            .ToList();

        var taken = match
            .NewEntities.SelectMany(x => x.Tables, (entity, table) => (entity, table))
            .Concat(
                match.Pairs.SelectMany(
                    x => x.Target.Without(x.Target.Tables, x.Source.Tables),
                    (pair, table) => (entity: pair.Target, table)
                )
            )
            .ToList();

        foreach (var (entity, table) in taken)
        {
            var holders = held.Where(x =>
                x.entity.QualifiedName != entity.QualifiedName
                && entity.Keys([x.table]).Intersect(entity.Keys([table])).Any()
            );

            foreach (var (other, _) in holders)
            {
                if (blockage.Holds(entity.QualifiedName))
                {
                    break;
                }

                if (CollectionThatBecomes(entity, table, other, match) is { } collection)
                {
                    BlockAsFormerCollection(entity, table, other, collection, blockage);

                    continue;
                }

                blockage.Block(
                    entity.QualifiedName,
                    $"`{entity.Name}` takes the name of the table \"{table.Name}\", which `{NameBeside(entity, other)}` still has. "
                        + "Rename or drop it in a migration before this one ('drop' destroys its rows), or take another name."
                );
            }
        }
    }

    // The collection whose table a new entity has for its own, where the entity that had the collection stays without it.
    private static string? CollectionThatBecomes(
        EntityShape entity,
        TableRef table,
        EntityShape other,
        SchemaMatch match
    )
    {
        if (
            !match.NewEntities.Contains(entity)
            || !entity.Keys([entity.Table]).Intersect(entity.Keys([table])).Any()
            || match.Pairs.FirstOrDefault(x => x.Source == other) is not { Target: var owner }
        )
        {
            return null;
        }

        return other
            .Model.Collections.Zip(other.CollectionTables, (x, held) => (x.Name, Table: held))
            .Where(x => entity.Keys([x.Table]).Intersect(entity.Keys([table])).Any())
            .Select(x => x.Name)
            .FirstOrDefault(x => owner.Model.Collections.All(y => y.Name != x));
    }

    private static void BlockAsFormerCollection(
        EntityShape entity,
        TableRef table,
        EntityShape other,
        string collection,
        Blockage blockage
    )
    {
        var owner = NameBeside(entity, other);

        blockage.Block(
            entity.QualifiedName,
            $"`{entity.Name}` has the table \"{table.Name}\" of the collection `{owner}.{collection}`. If its rows are to stay, write one `declare`"
        );

        blockage.Block(
            entity.QualifiedName,
            $"in place of this 'todo' and of that of `{owner}.{collection}`, which runs nothing and keeps the table:"
        );

        blockage.Block(
            entity.QualifiedName,
            $"`declare {{ alter entity {owner} {{ drop {collection} }}; create @table(\"{table.Name}\") entity {entity.Name} {{ … }} }} run {{}}`."
        );

        blockage.Block(
            entity.QualifiedName,
            "What it has to say, and the policies, are in the guide Migrations, 'A Collection That Becomes An Entity'."
        );

        BlockForLackingKeys(entity, KeysThatTheTableLacks(entity, other, collection), blockage);
    }

    // The table of a collection refers to its owner alone, and the 'declare' makes nothing.
    private static List<ForeignKeyDef> KeysThatTheTableLacks(
        EntityShape entity,
        EntityShape other,
        string collection
    )
    {
        var held = other
            .Model.Collections.Zip(other.CollectionForeignKeys, (x, keys) => (x.Name, Keys: keys))
            .Where(x => x.Name == collection)
            .SelectMany(x => x.Keys)
            .ToList();

        return
        [
            .. entity.ForeignKeys.Where(x =>
                !held.Any(y => y.References == x.References && y.Columns.Equals(x.Columns))
            ),
        ];
    }

    private static void BlockForLackingKeys(
        EntityShape entity,
        List<ForeignKeyDef> lacking,
        Blockage blockage
    )
    {
        if (lacking.Count == 0)
        {
            return;
        }

        var names = string.Join(", ", lacking.Select(x => $"\"{x.Name}\""));

        blockage.Block(
            entity.QualifiedName,
            $"The table lacks the foreign key {names}, as that of a collection refers to its owner alone, and `status` would say so (ORM645)."
        );

        // A 'declare' whose 'run' is for one database alone is refused on the other.
        if (!entity.Database.IsPostgreSqlAlone())
        {
            blockage.Block(
                entity.QualifiedName,
                "SQLite adds no foreign key to a table: there the `run` has a `sqlite::sql` that writes the table again with it."
            );
        }

        if (!entity.Database.IsSqliteAlone())
        {
            var made = PostgreSqlRenderer.Instance.Render(
                new AddForeignKeysStatement(entity.Table, lacking)
            );

            blockage.Block(
                entity.QualifiedName,
                $"On PostgreSQL the `run` makes it: `run {{ postgres::sql {{ {made}; }} }}`."
            );
        }
    }

    private static string NameBeside(EntityShape entity, EntityShape other) =>
        other.Module == entity.Module ? other.Name : other.QualifiedName.ToString();
}
