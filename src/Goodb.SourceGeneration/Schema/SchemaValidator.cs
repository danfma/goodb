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

        ValidateConstraintNames(entities, diagnostics);

        // An abstract entity emits no type; what it declares is a member of each entity that extends it.
        diagnostics.AddRange(
            entities
                .Where(x => !x.IsAbstract)
                .SelectMany(x => EntityMemberNames.Problems(x, convention))
        );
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
    private static void ValidateConstraints(
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    )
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

            foreach (var a in p.Annotations)
            {
                ValidateAnnotation(a, diagnostics);
            }
        }

        // Entity-level: `on (…)` targets + check refs (ORM031) + annotations.
        foreach (var c in entity.Constraints)
        {
            if (IgnoredByTheEntity(c) is { } ignored)
            {
                diagnostics.Add(ignored);
                continue;
            }

            if (ConstraintArguments.ShapeProblem(c) is { } shape)
            {
                diagnostics.Add(shape);
            }

            foreach (var target in c.Targets)
            {
                // A reference may be part of a unique constraint, and not of a key, which has to be a value.
                var candidates =
                    c.Kind == ConstraintKind.Primary
                        ? (IReadOnlyList<PropertyModel>)entity.Properties
                        : members;

                var member = candidates.FirstOrDefault(x => x.Name == target);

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

            CheckCondition(c, entity.Name, members, diagnostics);
        }

        foreach (var a in entity.References.SelectMany(x => x.Annotations))
        {
            ValidateAnnotation(a, diagnostics);
        }

        foreach (var a in entity.Annotations)
        {
            ValidateAnnotation(a, diagnostics);
        }
    }

    // Only these have a lowering at the level of the entity; any other one would have no effect.
    private static DiagnosticInfo? IgnoredByTheEntity(ConstraintModel constraint)
    {
        var problem = constraint.Kind switch
        {
            ConstraintKind.Check => null,
            ConstraintKind.Unique or ConstraintKind.Primary => constraint.Targets.Count > 0
                ? null
                : $"constraint '{KindName(constraint.Kind)}' of an entity names its members with 'on (…)'",
            _ => $"constraint '{KindName(constraint.Kind)}' belongs in the block of a member",
        };

        return problem is null
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                constraint.Location,
                new EquatableArray<string>([problem])
            );
    }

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
