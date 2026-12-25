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
    public static IReadOnlyList<DiagnosticInfo> Validate(IReadOnlyList<EntityModel> entities)
    {
        var defined = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            defined.Add(entity.Name);
        }

        var diagnostics = new List<DiagnosticInfo>();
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

            ValidateConstraints(entity, diagnostics);
        }

        ValidateConstraintNames(entities, diagnostics);
        diagnostics.AddRange(ReferencesToAbstract(entities));

        return diagnostics;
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

    // Feature 012 (ORM032): explicit `as {name}` constraint names must be unique within the module.
    private static void ValidateConstraintNames(
        IReadOnlyList<EntityModel> entities,
        List<DiagnosticInfo> diagnostics
    )
    {
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            foreach (var p in entity.Properties)
            {
                foreach (var c in p.Constraints)
                {
                    CheckName(c);
                }
            }

            foreach (var c in entity.Constraints)
            {
                CheckName(c);
            }
        }

        void CheckName(ConstraintModel c)
        {
            if (c.SqlName is { Length: > 0 } && !seen.Add(c.SqlName))
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.DuplicateConstraintName,
                        c.Location,
                        new EquatableArray<string>([c.SqlName])
                    )
                );
            }
        }
    }

    // Feature 012: constraint/annotation semantic checks (ORM030/ORM031/ORM036).
    private static void ValidateConstraints(EntityModel entity, List<DiagnosticInfo> diagnostics)
    {
        // Member-level: type compatibility (ORM030) + member-check member refs (ORM031) + annotations.
        foreach (var p in entity.Properties)
        {
            foreach (var c in p.Constraints)
            {
                if (!AppliesTo(c.Kind, GoodbType.From(p.DslType)))
                {
                    diagnostics.Add(TypeMismatch(c, p));
                }

                CheckExpression(c, entity, diagnostics);
                CheckArgumentLiterals(c, p, diagnostics);
            }

            foreach (var a in p.Annotations)
            {
                ValidateAnnotation(a, diagnostics);
            }
        }

        // Entity-level: `on (…)` targets + check refs (ORM031) + annotations.
        foreach (var c in entity.Constraints)
        {
            foreach (var target in c.Targets)
            {
                var member = entity.Properties.FirstOrDefault(x => x.Name == target);

                // A unique constraint may name a single reference: it is on the foreign key (023).
                if (
                    member is null
                    && c.Kind == ConstraintKind.Unique
                    && EntityColumns.ToOne(entity).Any(x => x.Name == target)
                )
                {
                    continue;
                }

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
                else if (!AppliesTo(c.Kind, GoodbType.From(member.DslType)))
                {
                    diagnostics.Add(TypeMismatch(c, member));
                }
            }

            CheckExpression(c, entity, diagnostics);
        }

        foreach (var a in entity.Annotations)
        {
            ValidateAnnotation(a, diagnostics);
        }
    }

    private static void CheckExpression(
        ConstraintModel constraint,
        EntityModel entity,
        List<DiagnosticInfo> diagnostics
    ) => CheckDefinition.Condition(constraint, entity, NamingConvention.SnakeCase, diagnostics);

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
                "Float"
                or "Double"
                    when IsBound(constraint.Kind) && !RealLiteral.IsInRange(text, member.DslType) =>
                    DiagnosticDescriptors.LiteralOfAnotherType,
                _ => null,
            };

            if (descriptor is null)
            {
                continue;
            }

            var args =
                descriptor == DiagnosticDescriptors.LiteralOfAnotherType
                    ? new[] { text, member.DslType, member.Name, HowToWrite(member.DslType) }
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

    /// <summary>How a literal of the type is written in a constraint, for the diagnostic.</summary>
    public static string HowToWrite(string dslType) =>
        dslType switch
        {
            "Uuid" => "write a Uuid in quotes",
            "Date" => "write \"yyyy-MM-dd\"",
            "Time" => "write \"HH:mm:ss\"",
            _ => "write a number in the range of the type",
        };

    // Whether the arguments of the constraint limit the value of the member by order.
    private static bool IsBound(ConstraintKind kind) =>
        kind
            is ConstraintKind.Max
                or ConstraintKind.Min
                or ConstraintKind.MaxExclusive
                or ConstraintKind.MinExclusive
                or ConstraintKind.Range;

    private static DiagnosticInfo TypeMismatch(ConstraintModel constraint, PropertyModel member) =>
        new(
            DiagnosticDescriptors.ConstraintTypeMismatch,
            constraint.Location,
            new EquatableArray<string>([KindName(constraint.Kind), member.Name, member.DslType])
        );

    private static void ValidateAnnotation(AnnotationModel a, List<DiagnosticInfo> diagnostics)
    {
        // v1 minimum annotation set: only `column("…")`.
        if (a.Name != "column")
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.InvalidAnnotationOrTarget,
                    a.Location,
                    new EquatableArray<string>([$"unknown annotation '{a.Name}'"])
                )
            );
            return;
        }

        if (a.Args.Count != 1 || !a.Args[0].IsString)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.InvalidAnnotationOrTarget,
                    a.Location,
                    new EquatableArray<string>([
                        "annotation 'column' takes a single string argument, e.g. column(\"name\")",
                    ])
                )
            );
        }
    }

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
            ConstraintKind.Primary or ConstraintKind.Concurrency => type.CanIdentify,
            // CheckExpression types the operands.
            ConstraintKind.Check => true,
            // unique/one_of compare the member's value.
            _ => type.IsComparable,
        };

    private static string KindName(ConstraintKind kind) =>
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
