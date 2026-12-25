using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Semantic validation over parsed entities (spec FR-004): every link must target a defined entity
/// (ORM002), reported with the target's source location.
/// </summary>
internal static class SchemaValidator
{
    public static IReadOnlyList<DiagnosticInfo> Validate(
        IReadOnlyList<EntityModel> entities,
        NamingConvention convention
    )
    {
        var defined = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            defined.Add(entity.Name);
        }

        var diagnostics = new List<DiagnosticInfo>();
        var keyTypes = EntityColumns.KeyTypes(entities);

        foreach (var entity in entities)
        {
            foreach (var reference in entity.References)
            {
                if (!defined.Contains(reference.TargetEntity))
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            DiagnosticDescriptors.UndefinedLinkTarget,
                            reference.TargetLocation,
                            new EquatableArray<string>([reference.Name, reference.TargetEntity])
                        )
                    );
                }
            }

            // Only the types of the members count here, so the convention of the column names does not.
            var members = EntityColumns.ConstraintMembers(
                entity,
                keyTypes,
                NamingConvention.Verbatim
            );

            ValidateConstraints(entity, members, diagnostics);
        }

        diagnostics.AddRange(entities.Where(x => !x.IsAbstract).SelectMany(UnusableTypeName));

        diagnostics.AddRange(
            entities.Where(x => !x.IsAbstract).SelectMany(TableShapeRules.Problems)
        );

        // An abstract entity emits no type; what it declares is a member of each entity that extends it.
        diagnostics.AddRange(
            entities
                .Where(x => !x.IsAbstract)
                .SelectMany(x => EntityMemberNames.Problems(x, convention))
        );
        diagnostics.AddRange(ReferencesToAbstract(entities));
        diagnostics.AddRange(ReferencesWithoutOneColumnKey(entities));

        return diagnostics;
    }

    // The entity is a class of its own name, which declares Equals and GetHashCode when it has a key.
    private static IEnumerable<DiagnosticInfo> UnusableTypeName(EntityModel entity)
    {
        var problem =
            !GeneratedName.CanNameType(entity.Name) ? "C# keeps that word for itself"
            : EntityEmitter.HasIdentity(entity) && entity.Name is "Equals" or "GetHashCode"
                ? "its class declares a method of that name"
            : null;

        if (problem is not null)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.NameCSharpCannotTake,
                entity.NameLocation,
                new EquatableArray<string>([
                    entity.Name,
                    "an entity",
                    problem,
                    "rename it; @table(\"…\") names its table",
                ])
            );
        }
    }

    // An abstract entity has no table for a column or a collection to point to. A reference that is inherited is
    // reported once, where it is declared.
    private static IEnumerable<DiagnosticInfo> ReferencesToAbstract(
        IReadOnlyList<EntityModel> entities
    )
    {
        var templates = new HashSet<string>(
            entities.Where(x => x.IsAbstract).Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        return entities
            .SelectMany(x => x.References)
            .Where(x => templates.Contains(x.TargetEntity))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.AbstractReferenceTarget,
                x.TargetLocation,
                new EquatableArray<string>([x.Name, x.TargetEntity])
            ))
            .Distinct();
    }

    // A reference is one column, which holds a key of one member: it cannot hold several, and there is nothing to hold
    // without any. One that is inherited is reported once, where it is declared.
    private static IEnumerable<DiagnosticInfo> ReferencesWithoutOneColumnKey(
        IReadOnlyList<EntityModel> entities
    ) =>
        entities
            .SelectMany(EntityColumns.ToOne)
            .SelectMany(x => Unholdable(x, entities))
            .Distinct();

    // An abstract target is refused for that (ORM096), and a missing one for that (ORM002).
    private static IEnumerable<DiagnosticInfo> Unholdable(
        ReferenceModel reference,
        IReadOnlyList<EntityModel> entities
    )
    {
        var target = entities.FirstOrDefault(x =>
            !x.IsAbstract && x.Name == reference.TargetEntity
        );

        if (target is null)
        {
            yield break;
        }

        var key = EntityColumns.KeyMembers(target);

        if (key.Count > 1)
        {
            yield return HeldByNoColumn(reference, target, key, entities);
        }
        else if (key.Count == 0)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.KeylessReference,
                reference.TargetLocation,
                new EquatableArray<string>([reference.Name, target.Name])
            );
        }
    }

    private static DiagnosticInfo HeldByNoColumn(
        ReferenceModel reference,
        EntityModel target,
        IReadOnlyList<string> key,
        IReadOnlyList<EntityModel> entities
    )
    {
        var optional = reference.IsRequired ? string.Empty : "?";

        // A part of the key can be a reference, held by a value of the type of the key it refers to.
        var members = EntityColumns.ConstraintMembers(
            target,
            EntityColumns.KeyTypes(entities),
            NamingConvention.Verbatim
        );

        var values = key.Select(name => members.FirstOrDefault(x => x.Name == name))
            .Where(x => x is not null)
            .Select(x => $"{reference.Name}_{x!.Name}: {x.DslType}{optional};");

        return new DiagnosticInfo(
            DiagnosticDescriptors.CompositeKeyReference,
            reference.TargetLocation,
            new EquatableArray<string>([
                reference.Name,
                target.Name,
                string.Join(", ", key),
                string.Join(" ", values),
            ])
        );
    }

    // Feature 012: constraint/annotation semantic checks (ORM030/ORM031/ORM036).
    private static void ValidateConstraints(
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    )
    {
        // Member-level: type compatibility (ORM030) + member-check member refs (ORM031).
        foreach (var p in entity.Properties)
        {
            foreach (var c in p.Constraints)
            {
                if (!AppliesTo(c.Kind, GoodbType.From(p.DslType)))
                {
                    diagnostics.Add(TypeMismatch(c, p));
                }
                else if (ConstraintArguments.ShapeProblem(c) is { } shape)
                {
                    diagnostics.Add(shape);
                }
                else
                {
                    diagnostics.AddRange(ConstraintArguments.ValueProblems(c, p));
                    CheckArgumentLiterals(c, p, diagnostics);
                }

                CheckCondition(c, entity.Name, members, diagnostics);
            }
        }

        // Entity-level: the members named (ORM031) + the references of a check.
        foreach (var c in entity.Constraints)
        {
            if (ConstraintArguments.ShapeProblem(c) is { } shape)
            {
                diagnostics.Add(shape);
            }

            foreach (var target in c.Targets.Distinct(System.StringComparer.Ordinal))
            {
                var member = members.FirstOrDefault(x => x.Name == target);

                if (member is null)
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            DiagnosticDescriptors.ConstraintUnknownMember,
                            c.Location,
                            new EquatableArray<string>([target, entity.Name])
                        )
                    );
                }
                else if (
                    c.Kind == ConstraintKind.Primary
                    && !CanBePartOfKey(entity, member, c.Targets)
                )
                {
                    diagnostics.Add(
                        Ignored(
                            c,
                            $"reference '{target}' cannot be in this key of '{entity.Name}': "
                                + "a key takes required references, along with another member"
                        )
                    );
                }
                else if (!AppliesTo(c.Kind, GoodbType.From(member.DslType)))
                {
                    diagnostics.Add(TypeMismatch(c, member));
                }
            }

            CheckCondition(c, entity.Name, members, diagnostics);
        }
    }

    // A key of one reference would give the entity no key that another could refer to.
    private static bool CanBePartOfKey(
        EntityModel entity,
        PropertyModel member,
        EquatableArray<string> targets
    ) =>
        entity.Properties.Any(x => x.Name == member.Name)
        || (targets.Count > 1 && !member.IsNullable);

    private static DiagnosticInfo Ignored(ConstraintModel constraint, string problem) =>
        new(
            DiagnosticDescriptors.InvalidAnnotationOrTarget,
            constraint.Location,
            new EquatableArray<string>([problem])
        );

    private static void CheckCondition(
        ConstraintModel constraint,
        string entity,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    ) =>
        CheckDefinition.Condition(
            constraint,
            entity,
            members,
            NamingConvention.SnakeCase,
            diagnostics
        );

    // A literal that bounds a member as an argument has to be of its type; a check types its own.
    private static void CheckArgumentLiterals(
        ConstraintModel constraint,
        PropertyModel member,
        List<DiagnosticInfo> diagnostics
    )
    {
        foreach (var argument in constraint.Args)
        {
            var text = argument.Value;

            var descriptor = member.DslType switch
            {
                "DateTime" when !InstantLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.NotAnInstant,
                "LocalDateTime" when !LocalDateTimeLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.NotALocalDateTime,
                "Decimal" when !DecimalLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.NotADecimal,
                "Date" when !DateLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.LiteralOfAnotherType,
                "Time" when !TimeLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.LiteralOfAnotherType,
                "Uuid" when !UuidLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.LiteralOfAnotherType,
                _ => null,
            };

            if (descriptor is null)
            {
                continue;
            }

            var args =
                descriptor == DiagnosticDescriptors.LiteralOfAnotherType
                    ? new[]
                    {
                        text,
                        member.DslType,
                        member.Name,
                        ConstraintArguments.HowToWrite(member.DslType),
                    }
                    : new[] { text, member.Name };

            diagnostics.Add(
                new DiagnosticInfo(
                    descriptor,
                    constraint.Location,
                    new EquatableArray<string>(args)
                )
            );
        }
    }

    private static DiagnosticInfo TypeMismatch(ConstraintModel constraint, PropertyModel member) =>
        new(
            DiagnosticDescriptors.ConstraintTypeMismatch,
            constraint.Location,
            new EquatableArray<string>([KindName(constraint.Kind), member.Name, member.DslType])
        );

    // Type applicability of a constraint kind to a member's GoodbQL value type.
    private static bool AppliesTo(ConstraintKind kind, GoodbType type) =>
        kind switch
        {
            ConstraintKind.MaxLength
            or ConstraintKind.MinLength
            or ConstraintKind.Length
            or ConstraintKind.Regex => type.IsText,
            ConstraintKind.Max
            or ConstraintKind.Min
            or ConstraintKind.MaxExclusive
            or ConstraintKind.MinExclusive
            or ConstraintKind.Range => type.IsNumeric || type.IsTemporal,
            ConstraintKind.Primary => type.CanIdentify,
            // The column starts at 0, which no other type takes on PostgreSQL.
            ConstraintKind.Concurrency => type.IsNumeric || type.IsText,
            // CheckDefinition types the operands.
            ConstraintKind.Check => true,
            // unique/one_of compare the member's value.
            _ => type.IsComparable,
        };

    public static string KindName(ConstraintKind kind) =>
        kind switch
        {
            ConstraintKind.Unique => "unique",
            ConstraintKind.Check => "check",
            ConstraintKind.OneOf => "one_of",
            ConstraintKind.Max => "max",
            ConstraintKind.Min => "min",
            ConstraintKind.MaxExclusive => "max_exclusive",
            ConstraintKind.MinExclusive => "min_exclusive",
            ConstraintKind.MaxLength => "max_length",
            ConstraintKind.MinLength => "min_length",
            ConstraintKind.Length => "length",
            ConstraintKind.Range => "range",
            ConstraintKind.Regex => "regex",
            ConstraintKind.Primary => "primary",
            ConstraintKind.Concurrency => "concurrency",
            _ => kind.ToString(),
        };
}
