using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a concrete entity needs for a database to create its table: a column, at most one primary key, whose
/// columns are there once and are never null (ORM036, ORM133), and names that hold on one line.
/// </summary>
internal static class TableShapeRules
{
    public static IEnumerable<DiagnosticInfo> Problems(EntityModel entity) =>
        Columns(entity).Concat(RepeatedTargets(entity)).Concat(Keys(entity)).Concat(Names(entity));

    private static IEnumerable<DiagnosticInfo> Columns(EntityModel entity)
    {
        if (entity.Properties.Count == 0 && !EntityColumns.ToOne(entity).Any())
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.EntityWithoutColumn,
                entity.NameLocation,
                new EquatableArray<string>([entity.Name])
            );
        }
    }

    private static IEnumerable<DiagnosticInfo> RepeatedTargets(EntityModel entity) =>
        entity.Constraints.SelectMany(constraint =>
            constraint
                .Targets.GroupBy(x => x, System.StringComparer.Ordinal)
                .Where(x => x.Count() > 1)
                .Select(x =>
                    Invalid(constraint.Location, $"'on (…)' names '{x.Key}' more than once")
                )
        );

    private static IEnumerable<DiagnosticInfo> Keys(EntityModel entity)
    {
        var members = entity.Properties.Where(x => x.IsPrimary).ToList();

        // One without 'on (…)' names no key, which is reported as such; neither does a member that cannot be one.
        var declared = entity
            .Constraints.Where(x => x.Kind == ConstraintKind.Primary && x.Targets.Count > 0)
            .ToList();

        var keys = members
            .Where(x =>
                ValueComparison.CanIdentify(x.DslType)
                && !x.Constraints.Any(c => c.Targets.Count > 0)
            )
            .Select(x => x.NameLocation)
            .Concat(declared.Select(x => (LocationInfo?)x.Location))
            .ToList();

        if (keys.Count > 1)
        {
            yield return Invalid(
                keys[1],
                $"entity '{entity.Name}' has more than one primary key; a key of several members is written "
                    + "constraint primary on (a, b); on the entity"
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
            .Where(x => x.NameOverride?.Any(c => SyntaxFacts.IsNewLine(c)) == true)
            .Select(x => Invalid(x.Location, "a database name cannot hold a line break"));
    }

    private static DiagnosticInfo Invalid(LocationInfo? location, string problem) =>
        new(
            DiagnosticDescriptors.InvalidAnnotationOrTarget,
            location,
            new EquatableArray<string>([problem])
        );
}
