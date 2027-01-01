using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>unique</c> of an entity, whether it is a constraint or an index.</summary>
/// <param name="Names">The members, as they are written.</param>
/// <param name="Columns">Their columns, by which <c>matched by</c> finds it.</param>
/// <param name="Location">Where it is declared.</param>
internal sealed record DeclaredUnique(
    IReadOnlyList<string> Names,
    HashSet<string> Columns,
    LocationInfo Location
)
{
    /// <summary>Whether a message names it without <c>@</c>.</summary>
    public bool IsNamedAsRule { get; private init; }

    /// <summary>Whether it says <c>distinct_nulls: false</c>.</summary>
    public bool AreNullsSame { get; private init; }

    /// <summary>The condition of the rows that it holds, in SQL, or null for every row.</summary>
    public string? Condition { get; private init; }

    /// <summary>Whether a trait or an abstract entity declares it, and not the entity itself.</summary>
    public bool IsInherited { get; private init; }

    /// <summary>Whether no row breaks <paramref name="other"/> without breaking it.</summary>
    public bool HoldsWhatIsHeldBy(DeclaredUnique other) =>
        Columns.SetEquals(other.Columns) && (Condition is null || Condition == other.Condition);

    /// <summary>Those of an entity, without one that names a member of no column or calls a function.</summary>
    public static IReadOnlyList<DeclaredUnique> Of(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var columnsByMember = EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        var members = EntityColumns.ConstraintMembers(entity, targets, convention);

        var ofMembers = entity.Properties.SelectMany(
            x => x.Constraints.Where(y => y.Kind == ConstraintKind.Unique),
            (member, x) => OfConstraint([member.Name], x, member.Trait)
        );

        var ofRules = entity
            .Constraints.Where(x => x.Kind == ConstraintKind.Unique)
            .Select(x => OfConstraint([.. x.Targets], x, x.Trait));

        var ofIndexes = entity.UniqueIndexesOverMembers.Select(OfIndex);

        return [.. ofMembers.Concat(ofRules).Concat(ofIndexes).OfType<DeclaredUnique>()];

        DeclaredUnique? OfConstraint(
            IReadOnlyList<string> names,
            ConstraintModel constraint,
            string? trait
        ) =>
            ColumnsOf(names) is { } columns
                ? new DeclaredUnique(names, columns, constraint.Location)
                {
                    IsNamedAsRule = constraint.IsNamedAsRule,
                    IsInherited = trait is not null || IsOutside(entity, constraint.Location),
                }
                : null;

        DeclaredUnique? OfIndex(IndexModel index)
        {
            var names = index.Members.Select(x => x.Name).ToList();

            if (ColumnsOf(names) is not { } columns)
            {
                return null;
            }

            // One that is not valid left the schema unread, so nothing is lost of what is wrong with it.
            var condition = IndexConditions.Of(index, entity, members, convention, database, []);

            return new DeclaredUnique(names, columns, index.Location)
            {
                IsNamedAsRule = index.IsNamedAsRule,
                IsInherited = index.Trait is not null || IsOutside(entity, index.Location),
                AreNullsSame = index.AreNullsSame,
                Condition = condition is null ? null : IndexConditions.Written(condition),
            };
        }

        HashSet<string>? ColumnsOf(IEnumerable<string> names) =>
            UniqueKeys.Columns(
                names,
                x => columnsByMember.TryGetValue(x, out var columns) ? columns : null
            );
    }

    // Nothing marks what comes from an abstract entity, which stands in another file or before what extends it.
    private static bool IsOutside(EntityModel entity, LocationInfo location) =>
        entity.NameLocation is { } name
        && (name.FilePath != location.FilePath || location.TextSpan.Start < name.TextSpan.Start);
}
