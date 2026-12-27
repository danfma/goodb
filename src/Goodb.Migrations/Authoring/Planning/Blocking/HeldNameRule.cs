using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// A kept table and a kept column hold the names of their keys and 'unique's in their database schema, which nothing
/// else of the schema may then take. The names of the checks of a table matter in that table alone, and those of an
/// external table are of another project (049).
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
            foreach (var (name, members) in WantedNames(entity))
            {
                var holder = held.FirstOrDefault(x =>
                    MemberDeclarations.IsSameName(x.Schema, entity.Table.Schema!)
                    && MemberDeclarations.IsSameName(x.Name, name)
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

    // Those that the entity takes in its database schema, each with the members that it is over.
    private static IEnumerable<(string Name, IReadOnlyList<string?> Members)> WantedNames(
        EntityShape entity
    ) =>
        entity
            .Constraints.Where(IsIndex)
            .Select(x => (x.DatabaseName, (IReadOnlyList<string?>)[.. x.Members]))
            .Concat(
                entity.Indexes.Select(x =>
                    (x.DatabaseName, (IReadOnlyList<string?>)[.. x.Declaration.NamedMembers])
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
                pair.Difference.GoneMembers.SelectMany(member =>
                    pair.Source.ConstraintsOf(member.Name)
                        .Where(x => x.Role == ConstraintRole.Unique)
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
