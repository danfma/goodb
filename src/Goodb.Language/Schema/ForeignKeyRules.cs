using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What is wrong with the <c>@foreign_key</c>s of entities (076, ORM558 to ORM563).</summary>
internal static class ForeignKeyRules
{
    /// <param name="entities">The entities of one file, which are what is reported on.</param>
    /// <param name="referred">The entities that they reach.</param>
    /// <param name="reachable">The same entities, the templates among them.</param>
    /// <param name="convention">The naming convention of the project.</param>
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<EntityModel> entities,
        ReferenceTargets referred,
        IReadOnlyList<EntityModel> reachable,
        NamingConvention convention
    ) =>
        // What a template declares is found again in each entity that extends it, and told once.
        entities
            .Where(x => x.IsExternal)
            .SelectMany(OfExternal)
            .Concat(
                InheritedProblems.ToldOnce(
                    entities.Where(x => !x.IsExternal),
                    entity =>
                        entity
                            .ForeignKeys.Where(key => key.Held is null)
                            .SelectMany(key => OfTarget(entity, key, reachable))
                )
            )
            .Concat(
                InheritedProblems.ToldOnce(
                    entities.Where(x => !x.IsTemplate && !x.IsExternal),
                    x => OfColumns(x, referred, convention)
                )
            )
            .Distinct();

    private static IEnumerable<DiagnosticInfo> OfExternal(EntityModel entity) =>
        entity.ForeignKeys.Select(x =>
            Told(DiagnosticDescriptors.ForeignKeyOfExternal, x.Location, entity.Name)
        );

    // A target that several modules declare is told as ambiguous (ORM043).
    private static IEnumerable<DiagnosticInfo> OfTarget(
        EntityModel entity,
        ForeignKeyModel key,
        IReadOnlyList<EntityModel> reachable
    )
    {
        if (key.IsAmbiguous)
        {
            yield break;
        }

        var meant = reachable.Where(key.Means).ToList();

        if (meant.Count == 0)
        {
            yield return Told(
                DiagnosticDescriptors.UndefinedLinkTarget,
                key.TargetLocation,
                "@foreign_key",
                key.TargetAsWritten
            );
        }
        else if (meant.All(x => x.IsTemplate))
        {
            var reason =
                meant[0].Kind == EntityKind.Trait
                    ? "which is a trait and has no table"
                    : "which is an abstract entity and has no table";

            yield return Told(
                DiagnosticDescriptors.ForeignKeyUnknownName,
                key.TargetLocation,
                entity.Name,
                key.TargetAsWritten,
                reason
            );
        }
    }

    private static IEnumerable<DiagnosticInfo> OfColumns(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var taken = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var key in entity.ForeignKeys.Where(x => x.Held is null))
        {
            if (referred.Target(key) is not { } target)
            {
                continue;
            }

            var (sides, unread) = SidesOf(entity, key, target, referred, convention);

            var problem = sides is null
                ? unread
                : Mismatched(entity, key, sides)
                    ?? NotAKey(entity, key, sides.Target, sides.Other, referred, convention)
                    ?? DeleteRule(entity, key, sides.Own)
                    ?? Repeated(entity, key, sides, referred, convention, taken);

            if (problem is { } found)
            {
                yield return found;
            }
        }
    }

    // The columns that the two sides name, or why one of them cannot be read.
    private static (NamedSides? Sides, DiagnosticInfo? Problem) SidesOf(
        EntityModel entity,
        ForeignKeyModel key,
        EntityModel target,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var own = ForeignKeySides.Columns(
            entity,
            key.Members.Select(x => x.Name),
            referred,
            convention,
            out var unknown
        );

        if (own is null)
        {
            return (null, Unknown(entity, entity, key.Members, unknown!));
        }

        var other =
            key.TargetMembers.Count == 0
                ? ForeignKeySides.KeyOf(target, referred, convention)
                : ForeignKeySides.Columns(
                    target,
                    key.TargetMembers.Select(x => x.Name),
                    referred,
                    convention,
                    out unknown
                );

        if (other is not null)
        {
            return (new NamedSides(target, own, other), null);
        }

        var problem =
            key.TargetMembers.Count == 0
                ? Told(
                    DiagnosticDescriptors.ForeignKeyUnknownName,
                    key.TargetLocation,
                    entity.Name,
                    key.TargetAsWritten,
                    "which has no primary key to refer to; name its columns in parentheses"
                )
                : Unknown(entity, target, key.TargetMembers, unknown!);

        return (null, problem);
    }

    // The columns go in pairs of one type.
    private static DiagnosticInfo? Mismatched(
        EntityModel entity,
        ForeignKeyModel key,
        NamedSides sides
    ) =>
        Mismatch(sides.Own, sides.Other) is { } why
            ? Told(
                DiagnosticDescriptors.ForeignKeyUnpaired,
                key.Location,
                entity.Name,
                key.TargetAsWritten,
                why
            )
            : null;

    private static DiagnosticInfo Unknown(
        EntityModel entity,
        EntityModel holder,
        IEnumerable<ForeignKeyName> names,
        string unknown
    ) =>
        Told(
            DiagnosticDescriptors.ForeignKeyUnknownName,
            names.First(x => x.Name == unknown).Location,
            entity.Name,
            unknown,
            holder.Properties.Any(x => x.Name == unknown && x.IsValueCollection)
                ? "which is a collection of values, and no key is made of one"
                : $"which is no value member and no reference of '{holder.Name}' with such a column"
        );

    private static string? Mismatch(
        IReadOnlyList<KeySideColumn> own,
        IReadOnlyList<KeySideColumn> other
    )
    {
        if (own.Count != other.Count)
        {
            return $"{Listed(own)} are {own.Count} columns and {Listed(other)} are {other.Count}";
        }

        var twice = RepeatedIn(own) ?? RepeatedIn(other);

        if (twice is not null)
        {
            return $"the column '{twice}' is named twice";
        }

        return own.Zip(other, (x, y) => (Own: x, Other: y))
            .Where(x => x.Own.DslType != x.Other.DslType || x.Own.ColumnType != x.Other.ColumnType)
            .Select(x =>
                $"the column '{x.Own.Column}' is {TypeOf(x.Own)} and '{x.Other.Column}' {TypeOf(x.Other)}"
            )
            .FirstOrDefault();
    }

    private static string? RepeatedIn(IReadOnlyList<KeySideColumn> side) =>
        side.GroupBy(x => x.Column).FirstOrDefault(x => x.Count() > 1)?.Key;

    private static string TypeOf(KeySideColumn column) =>
        column.ColumnType is { } type ? $"'{type.Sql}'" : $"a {column.DslType}";

    // The primary key of the target, or a 'unique' over exactly those columns, in any order.
    private static DiagnosticInfo? NotAKey(
        EntityModel entity,
        ForeignKeyModel key,
        EntityModel target,
        IReadOnlyList<KeySideColumn> other,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        if (ForeignKeySides.IsKey(target, other, referred, convention))
        {
            return null;
        }

        var named = string.Join(", ", key.TargetMembers.Select(x => x.Name));

        return Told(
            DiagnosticDescriptors.ForeignKeyWithoutUnique,
            key.TargetLocation,
            entity.Name,
            key.TargetAsWritten,
            named,
            $"@unique({named})"
        );
    }

    private static DiagnosticInfo? DeleteRule(
        EntityModel entity,
        ForeignKeyModel key,
        IReadOnlyList<KeySideColumn> own
    )
    {
        if (key.OnDelete is not { } clause)
        {
            return null;
        }

        var required = own.Where(x => !x.IsNullable).Select(x => $"'{x.Column}'").ToList();

        var why =
            clause.Action is not { } action
                ? $"takes {string.Join(", ", ForeignKeyActionWords.All.Select(x => $"\"{x}\""))}, "
                    + $"and not \"{clause.Written}\""
            : action == ForeignKeyDeleteRule.Null && required.Count > 0
                ? "cannot be \"set_null\", which writes NULL in every column of the key, and "
                    + $"{string.Join(", ", required)} {(required.Count == 1 ? "is" : "are")} required"
            : null;

        return why is null
            ? null
            : Told(DiagnosticDescriptors.ForeignKeyDeleteRule, key.Location, entity.Name, why);
    }

    // The same columns to the same target as a reference, or the same pairs as another '@foreign_key'.
    private static DiagnosticInfo? Repeated(
        EntityModel entity,
        ForeignKeyModel key,
        NamedSides sides,
        ReferenceTargets referred,
        NamingConvention convention,
        HashSet<string> taken
    )
    {
        var (target, own, other) = sides;
        var columns = own.Select(x => x.Column).ToList();

        var reference = EntityColumns
            .ToOne(entity)
            .FirstOrDefault(x =>
                referred.Target(x) is { } reached
                && reached.Module == target.Module
                && reached.Name == target.Name
                && new HashSet<string>(columns).SetEquals(
                    referred.ColumnsOf(entity, x, convention).Select(c => c.Column)
                )
            );

        var pairs = own.Zip(other, (x, y) => $"{x.Column}>{y.Column}")
            .OrderBy(x => x, System.StringComparer.Ordinal);

        var isNew = taken.Add($"{target.Module}.{target.Name}({string.Join(",", pairs)})");

        var said =
            reference is not null ? $"the key of the reference '{reference.Name}'"
            : !isNew ? "that of another '@foreign_key'"
            : null;

        return said is null
            ? null
            : Told(
                DiagnosticDescriptors.ForeignKeyRepeated,
                key.Location,
                entity.Name,
                string.Join(", ", columns),
                key.TargetAsWritten,
                said
            );
    }

    private static string Listed(IReadOnlyList<KeySideColumn> side) =>
        "(" + string.Join(", ", side.Select(x => x.Column)) + ")";

    private static DiagnosticInfo Told(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] said
    ) => new(descriptor, location, new EquatableArray<string>(said));

    private sealed record NamedSides(
        EntityModel Target,
        IReadOnlyList<KeySideColumn> Own,
        IReadOnlyList<KeySideColumn> Other
    );
}
