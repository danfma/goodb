using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a concrete entity needs for a database to create its table: a column, at most one primary key, whose
/// columns are there once and are never null (ORM036, ORM133), and names that hold on one line.
/// </summary>
internal static class TableShapeRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        TargetDatabase database,
        ReferenceTargets? referred = null,
        NamingConvention convention = NamingConvention.SnakeCase
    ) =>
        Columns(entity, database)
            .Concat(RepeatedTargets(entity, referred, convention))
            .Concat(Keys(entity))
            .Concat(Names(entity));

    private static IEnumerable<DiagnosticInfo> Columns(EntityModel entity, TargetDatabase database)
    {
        if (entity.Properties.Count == 0 && !EntityColumns.ToOne(entity).Any())
        {
            yield return new DiagnosticInfo(
                database.IsPostgreSqlAlone()
                    ? DiagnosticDescriptors.EntityWithoutColumnOnPostgreSql
                    : DiagnosticDescriptors.EntityWithoutColumn,
                entity.NameLocation,
                new EquatableArray<string>([entity.Name])
            );
        }
    }

    private static IEnumerable<DiagnosticInfo> RepeatedTargets(
        EntityModel entity,
        ReferenceTargets? referred,
        NamingConvention convention
    )
    {
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf = referred is null
            ? null
            : r => referred.ColumnsOf(entity, r, convention);

        return entity.Constraints.SelectMany(x =>
            RepeatedTargets(x).Concat(NamedByTwoNames(entity, x, columnsOf))
        );
    }

    /// <summary>ORM036 for each member that a constraint of an entity names twice: no database takes it.</summary>
    public static IEnumerable<DiagnosticInfo> RepeatedTargets(ConstraintModel constraint) =>
        constraint
            .Targets.GroupBy(x => x, System.StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x => Invalid(constraint.Location, $"'{x.Key}' is named more than once"));

    // 'reference.part' is the column of the whole reference too, and of the member that holds a shared part (040).
    private static IEnumerable<DiagnosticInfo> NamedByTwoNames(
        EntityModel entity,
        ConstraintModel constraint,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf
    )
    {
        var targets = constraint.Targets.Distinct(System.StringComparer.Ordinal).ToList();

        return ColumnNames(entity, targets, columnsOf)
            .GroupBy(x => x, System.StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x => Invalid(constraint.Location, $"'{x.Key}' is named more than once"));
    }

    /// <summary>
    /// For each name of a key, the one under which its column is counted among them: two that are equal name one column.
    /// </summary>
    public static IReadOnlyList<string> ColumnNames(
        EntityModel entity,
        IReadOnlyList<string> targets,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf = null
    )
    {
        var names = targets.Select(x => ColumnName(entity, x, targets, columnsOf)).ToList();

        // A shared part may be held by a whole reference, which has the column of each of its own parts.
        return
        [
            .. names.Select(x => names.Contains(PartName.MemberOf(x)) ? PartName.MemberOf(x) : x),
        ];
    }

    // The one name under which a column is counted among those of a key.
    private static string ColumnName(
        EntityModel entity,
        string name,
        IReadOnlyList<string> targets,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf
    )
    {
        if (PartName.PartOf(name) is not { } part)
        {
            return name;
        }

        var member = PartName.MemberOf(name);

        // The whole reference has the column already.
        if (targets.Contains(member))
        {
            return member;
        }

        var reference = entity.References.FirstOrDefault(x => x.Name == member);

        if (reference is null)
        {
            return name;
        }

        var direct = reference.Shared.FirstOrDefault(x => x.Part == part)?.Member;

        if (direct is not null)
        {
            return direct;
        }

        if (columnsOf is not null)
        {
            var holders = PartName
                .Named(name, columnsOf(reference))
                .Select(x => x.Holder)
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (holders is [var only])
            {
                return only;
            }
        }

        return name;
    }

    private static IEnumerable<DiagnosticInfo> Keys(EntityModel entity)
    {
        var members = entity.Properties.Where(x => x.IsPrimary).ToList();

        // One that names no member names no key, which is reported as such; neither does a member that cannot be one.
        var declared = entity
            .Constraints.Where(x => x.Kind == ConstraintKind.Primary && x.Targets.Count > 0)
            .ToList();

        var keys = members
            .Where(x => GoodbType.From(x.DslType).CanIdentify)
            .Select(x => (Location: x.NameLocation, Members: x.Name))
            .Concat(
                declared.Select(x =>
                    (Location: (LocationInfo?)x.Location, Members: string.Join(", ", x.Targets))
                )
            )
            .ToList();

        if (keys.Count > 1)
        {
            // The keys are named: entities that inherit one of them may each add their own.
            yield return Invalid(
                keys[1].Location,
                $"entity '{entity.Name}' has more than one primary key, ({keys[0].Members}) and "
                    + $"({keys[1].Members}); a key of several members is written @primary(a, b) in front of the entity"
            );
        }

        var targets = declared.SelectMany(x => x.Targets).ToList();

        foreach (var member in entity.Properties)
        {
            if (member.IsNullable && (member.IsPrimary || targets.Contains(member.Name)))
            {
                yield return Invalid(
                    member.NameLocation,
                    $"'{member.Name}' is part of the primary key and cannot be optional"
                );
            }
        }
    }

    private static IEnumerable<DiagnosticInfo> Names(EntityModel entity)
    {
        var names = entity
            .Properties.Select(x => (x.NameOverride, Location: x.NameLocation))
            .Concat(entity.References.Select(x => (x.NameOverride, Location: x.NameLocation)))
            .Concat([
                (entity.NameOverride, Location: entity.NameLocation),
                (NameOverride: entity.SchemaOverride, Location: entity.NameLocation),
            ]);

        return names
            .Where(x => x.NameOverride?.Any(c => CSharpLexicalRules.IsNewLine(c)) == true)
            .Select(x => Invalid(x.Location, "a database name cannot hold a line break"));
    }

    private static DiagnosticInfo Invalid(LocationInfo? location, string problem) =>
        new(
            DiagnosticDescriptors.InvalidAnnotationOrTarget,
            location,
            new EquatableArray<string>([problem])
        );
}
