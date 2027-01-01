using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// A kept table and a kept column hold the names of their keys and 'unique's in their database schema, which nothing
/// else of the schema may then take. The names of the checks of a table matter in that table alone, and those of an
/// external table are of another project (049). SQLite alone has no names of constraints in a schema: those count in
/// their table, and the indexes have a set of their own, of whole names (095).
/// </summary>
internal static class HeldNameRule
{
    public static void Apply(SchemaMatch match, ReplayedSchema replayed, Blockage blockage)
    {
        var held = HeldNames(match, replayed, blockage).ToList();

        var free = match
            .NewEntities.Concat(match.Pairs.Select(x => x.Target))
            .Where(x => !x.Model.IsExternal && !blockage.Holds(x.QualifiedName))
            .ToList();

        foreach (var entity in free)
        {
            foreach (var (name, members, kind) in WantedNames(entity))
            {
                var holder = held.FirstOrDefault(x =>
                    Takes(x, entity, name, kind)
                    && !(x.Entity == entity.QualifiedName && members.Contains(x.Member))
                );

                if (holder is not null)
                {
                    blockage.Block(
                        entity.QualifiedName,
                        $"\"{name}\" is the name of {WordOf(holder.Kind)} that `{holder.Entity}` keeps: "
                            + "give the one of the schema another with `name:`."
                    );
                }
            }
        }
    }

    // Whether what is held leaves no room for a name that the entity wants.
    private static bool Takes(HeldName held, EntityShape entity, string name, HeldKind wanted)
    {
        var isInSchema = MemberDeclarations.IsSameName(held.Schema, entity.Table.Schema!);

        if (!entity.Database.IsSqliteAlone())
        {
            return isInSchema && MemberDeclarations.IsSameName(held.Name, name);
        }

        return held.Kind == wanted
            && (
                wanted == HeldKind.Index
                    ? isInSchema && SqliteNameComparer.Instance.Equals(held.Name, name)
                    : held.Entity == entity.QualifiedName
                        && MemberDeclarations.IsSameName(held.Name, name)
            );
    }

    // Those that the entity takes in its database schema, each with the members that it is over.
    private static IEnumerable<(
        string Name,
        IReadOnlyList<string?> Members,
        HeldKind Kind
    )> WantedNames(EntityShape entity) =>
        entity
            .Constraints.Where(IsIndex)
            .Select(x =>
                (x.DatabaseName, (IReadOnlyList<string?>)[.. x.Members], HeldKind.Constraint)
            )
            .Concat(
                entity.Indexes.Select(x =>
                    (
                        x.DatabaseName,
                        (IReadOnlyList<string?>)[.. x.Declaration.NamedMembers],
                        HeldKind.Index
                    )
                )
            );

    private static string WordOf(HeldKind kind) =>
        kind == HeldKind.Index ? "an index" : "a constraint";

    // The names that stay: those of kept tables, and of each 'unique' that a column keeps or is about to.
    private static IEnumerable<HeldName> HeldNames(
        SchemaMatch match,
        ReplayedSchema replayed,
        Blockage blockage
    )
    {
        var left = match.GoneEntities.Concat(match.LeftBehind).ToList();

        return OfKeptTables(left)
            .Concat(OfTablesKeptBefore(match, replayed))
            .Concat(OfKeptColumns(match, replayed, blockage, left))
            .Concat(OfLeavingMembers(match, blockage))
            .Concat(OfBlockedEntities(match, blockage));
    }

    private static IEnumerable<HeldName> OfKeptTables(IEnumerable<EntityShape> left) =>
        left.Where(x => !x.Model.IsExternal)
            .SelectMany(entity =>
                entity
                    .Constraints.Where(IsIndex)
                    .Select(x => new HeldName(
                        entity.Table.Schema!,
                        entity.QualifiedName,
                        Member: null,
                        x.DatabaseName
                    ))
                    .Concat(IndexesOf(entity))
            );

    // The shape of a table that was kept before has the columns that its references would have now, and not what is over a
    // part that left the key of a target. The table has both under the names that they had (225).
    private static IEnumerable<HeldName> OfTablesKeptBefore(
        SchemaMatch match,
        ReplayedSchema replayed
    ) =>
        match
            .LeftBehind.Where(x => !x.Model.IsExternal)
            .SelectMany(entity =>
            {
                var (keys, indexes) = replayed.NamesKeptBy(
                    replayed.Kept(entity.Module, entity.Name)!
                );

                return keys.Select(x => Held(x, HeldKind.Constraint))
                    .Concat(indexes.Select(x => Held(x, HeldKind.Index)));

                HeldName Held(string name, HeldKind kind) =>
                    new(entity.Table.Schema!, entity.QualifiedName, Member: null, name, kind);
            });

    // Those of a table that stays as it is: a member that is kept alone takes the indexes over it away (063).
    private static IEnumerable<HeldName> IndexesOf(EntityShape entity) =>
        entity.Indexes.Select(x => new HeldName(
            entity.Table.Schema!,
            entity.QualifiedName,
            Member: null,
            x.DatabaseName,
            HeldKind.Index
        ));

    // A column that comes back in this migration gives its name up.
    private static IEnumerable<HeldName> OfKeptColumns(
        SchemaMatch match,
        ReplayedSchema replayed,
        Blockage blockage,
        IEnumerable<EntityShape> left
    )
    {
        // A blocked entity does not move to the schema that the project gives it.
        var schemas = left.Concat(
                match.Pairs.Select(x => blockage.Holds(x.QualifiedName) ? x.Source : x.Target)
            )
            .ToDictionary(x => x.QualifiedName, x => x.Table.Schema!);

        return replayed
            .KeptColumns.Where(x => !ComesBack(match, blockage, x))
            .SelectMany(x => x.Uniques, (column, unique) => (Column: column, Unique: unique))
            .Select(x =>
                (
                    x.Column,
                    x.Unique,
                    Entity: QualifiedEntityName.From(x.Column.Module, x.Column.Entity)
                )
            )
            .Where(x => schemas.ContainsKey(x.Entity))
            .Select(x => new HeldName(schemas[x.Entity], x.Entity, x.Column.Member, x.Unique));
    }

    // Those of a blocked entity are among all of its names, below.
    private static IEnumerable<HeldName> OfLeavingMembers(SchemaMatch match, Blockage blockage) =>
        match
            .Pairs.Where(x => !x.Source.Model.IsExternal && !blockage.Holds(x.QualifiedName))
            .SelectMany(pair =>
                pair.Difference.GoneMembers.Where(x => !x.IsComputed)
                    .SelectMany(member =>
                        pair.Source.Constraints.Where(x => x.StaysWith(member.Name))
                            .Select(x => new HeldName(
                                pair.Target.Table.Schema!,
                                pair.QualifiedName,
                                member.Name,
                                x.DatabaseName
                            ))
                    )
            );

    // A blocked entity stays as it is, live or kept, with its names.
    private static IEnumerable<HeldName> OfBlockedEntities(SchemaMatch match, Blockage blockage) =>
        match
            .Pairs.Where(x => !x.Source.Model.IsExternal && blockage.Holds(x.QualifiedName))
            .SelectMany(pair =>
                pair.Source.Constraints.Where(IsIndex)
                    .SelectMany(x =>
                        x.Members.Select(member => new HeldName(
                            pair.Source.Table.Schema!,
                            pair.QualifiedName,
                            member,
                            x.DatabaseName
                        ))
                    )
                    .Concat(IndexesOf(pair.Source))
            );

    private static bool ComesBack(SchemaMatch match, Blockage blockage, KeptColumn column) =>
        match.Pairs.Any(x =>
            x.Module == column.Module
            && x.Name == column.Entity
            && !blockage.Holds(x.QualifiedName)
            && x.Target.Member(column.Member) is not null
        );

    private static bool IsIndex(ComparedConstraint constraint) =>
        constraint.Role is ConstraintRole.PrimaryKey or ConstraintRole.Unique;
}
