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
        diagnostics.AddRange(ReferencesToCompositeKeys(entities));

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
                DiagnosticDescriptors.UnusableName,
                entity.NameLocation,
                new EquatableArray<string>([
                    entity.Name,
                    "an entity",
                    problem,
                    "rename it; db(\"…\") names its table",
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

    // A reference is one column, which cannot hold a key of several members. One that is inherited is reported once,
    // where it is declared.
    private static IEnumerable<DiagnosticInfo> ReferencesToCompositeKeys(
        IReadOnlyList<EntityModel> entities
    ) =>
        entities
            .SelectMany(EntityColumns.ToOne)
            .Select(x => (Reference: x, Target: CompositeKeyTarget(x, entities)))
            .Where(x => x.Target is not null)
            .Select(x => HeldByNoColumn(x.Reference, x.Target!))
            .Distinct();

    private static EntityModel? CompositeKeyTarget(
        ReferenceModel reference,
        IReadOnlyList<EntityModel> entities
    ) =>
        entities.FirstOrDefault(x =>
            !x.IsAbstract
            && x.Name == reference.TargetEntity
            && EntityColumns.KeyMembers(x).Count > 1
        );

    private static DiagnosticInfo HeldByNoColumn(ReferenceModel reference, EntityModel target)
    {
        var key = EntityColumns.KeyMembers(target);
        var optional = reference.IsRequired ? string.Empty : "?";

        var values = key.Select(name => target.Properties.FirstOrDefault(x => x.Name == name))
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
                if (c.Targets.Count > 0)
                {
                    diagnostics.Add(TargetsOfAMember(c));
                    continue;
                }

                if (!AppliesTo(c.Kind, p.DslType))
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
                }

                ValidateOperands(c, entity.Name, p, members, diagnostics);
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
                else if (!AppliesTo(c.Kind, member.DslType))
                {
                    diagnostics.Add(TypeMismatch(c, member));
                }
            }

            ValidateOperands(c, entity.Name, member: null, members, diagnostics);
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

    // A constraint of a member is on that member; other members would be ignored.
    private static DiagnosticInfo TargetsOfAMember(ConstraintModel constraint)
    {
        var name = KindName(constraint.Kind);

        var advice = constraint.Kind switch
        {
            ConstraintKind.Unique or ConstraintKind.Primary =>
                $"write it on the entity, such as constraint {name} on (a, b);",
            ConstraintKind.Check => "write check (…) without it",
            _ => "remove it",
        };

        return Ignored(constraint, $"constraint '{name}' of a member takes no 'on (…)'; {advice}");
    }

    // Only these have a lowering at the level of the entity; any other one would have no effect.
    private static DiagnosticInfo? IgnoredByTheEntity(ConstraintModel constraint)
    {
        var problem = constraint.Kind switch
        {
            ConstraintKind.Check => constraint.Targets.Count == 0
                ? null
                : "constraint 'check' names its members in the expression and takes no 'on (…)'",
            ConstraintKind.Unique or ConstraintKind.Primary => constraint.Targets.Count > 0
                ? null
                : $"constraint '{KindName(constraint.Kind)}' of an entity names its members with 'on (…)'",
            _ => $"constraint '{KindName(constraint.Kind)}' belongs in the block of a member",
        };

        return problem is null ? null : Ignored(constraint, problem);
    }

    private static DiagnosticInfo Ignored(ConstraintModel constraint, string problem) =>
        new(
            DiagnosticDescriptors.InvalidAnnotationOrTarget,
            constraint.Location,
            new EquatableArray<string>([problem])
        );

    // What a constraint compares, one operand at a time, and then, when each is fine, its check as a whole.
    private static void ValidateOperands(
        ConstraintModel constraint,
        string entity,
        PropertyModel? member,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    )
    {
        var reported = diagnostics.Count;

        CheckMemberRefs(constraint, entity, members, diagnostics);
        CheckComparedMembers(constraint, entity, members, diagnostics);
        CheckLiterals(constraint, member, members, diagnostics);

        if (
            constraint.Kind == ConstraintKind.Check
            && constraint.CheckTokens.Count > 0
            && diagnostics.Count == reported
            && CheckCondition.Problem(constraint.CheckTokens, members) is { } problem
        )
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnrunnableCheck,
                    constraint.Location,
                    new EquatableArray<string>([entity, problem])
                )
            );
        }
    }

    // Every member a check names is an operand of a comparison: the expression has neither functions nor null.
    private static void CheckMemberRefs(
        ConstraintModel c,
        string entity,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    )
    {
        for (var i = 0; i < c.CheckTokens.Count; i++)
        {
            var token = c.CheckTokens[i];

            if (token.Kind != CheckTokenKind.Identifier)
            {
                continue;
            }

            var member = members.FirstOrDefault(x => x.Name == token.Text);

            if (member is null)
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.ConstraintUnknownMember,
                        c.Location,
                        new EquatableArray<string>([token.Text, entity])
                    )
                );
            }
            else if (
                !ValueComparison.IsComparable(member.DslType)
                || (
                    !ValueComparison.IsSortable(member.DslType)
                    && (
                        IsOrdering(c.CheckTokens, i, step: -1)
                        || IsOrdering(c.CheckTokens, i, step: 1)
                    )
                )
            )
            {
                diagnostics.Add(TypeMismatch(c, member));
            }
        }
    }

    // A check compares two members only if their types compare. An instant and a wall-clock time have a diagnostic of
    // their own.
    private static void CheckComparedMembers(
        ConstraintModel constraint,
        string entity,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    )
    {
        var tokens = constraint.CheckTokens;

        for (var i = 0; i < tokens.Count; i++)
        {
            if (!CheckExpression.IsComparison(tokens, i))
            {
                continue;
            }

            var left = Member(CheckExpression.Operand(tokens, i, step: -1));
            var right = Member(CheckExpression.Operand(tokens, i, step: 1));

            if (left is null || right is null)
            {
                continue;
            }

            if (!ValueComparison.Mixes(left.DslType, right.DslType))
            {
                // JsonText compares with nothing, which is said of the member itself.
                if (
                    ValueComparison.IsComparable(left.DslType)
                    && ValueComparison.IsComparable(right.DslType)
                    && !ValueComparison.Compares(left.DslType, right.DslType)
                )
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            DiagnosticDescriptors.ComparedMembersOfOtherTypes,
                            constraint.Location,
                            new EquatableArray<string>([
                                entity,
                                left.DslType,
                                left.Name,
                                right.DslType,
                                right.Name,
                            ])
                        )
                    );
                }

                continue;
            }

            var (instant, wallClock) = left.DslType == "DateTime" ? (left, right) : (right, left);

            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.MixedDateTimeTypes,
                    constraint.Location,
                    new EquatableArray<string>([
                        entity,
                        instant.DslType,
                        instant.Name,
                        wallClock.DslType,
                        wallClock.Name,
                    ])
                )
            );
        }

        PropertyModel? Member(string? name) => members.FirstOrDefault(x => x.Name == name);
    }

    // A literal that bounds a member, as an argument or in a check, has to be of its type.
    private static void CheckLiterals(
        ConstraintModel constraint,
        PropertyModel? member,
        IReadOnlyList<PropertyModel> members,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (member is not null)
        {
            foreach (var argument in constraint.Args)
            {
                CheckLiteral(argument.Value, member);
            }
        }

        for (var i = 0; i < constraint.CheckTokens.Count; i++)
        {
            var token = constraint.CheckTokens[i];

            if (token.Kind is not (CheckTokenKind.String or CheckTokenKind.Number))
            {
                continue;
            }

            var compared = CheckExpression.ComparedMember(constraint.CheckTokens, i);

            if (members.FirstOrDefault(x => x.Name == compared) is not { } other)
            {
                continue;
            }

            var literal = new ConstraintArg(null, token.Text, token.Kind == CheckTokenKind.String);

            if (ConstraintArguments.IsWrittenAs(other.DslType, literal))
            {
                CheckLiteral(token.Text, other);
            }
            else
            {
                Report(
                    DiagnosticDescriptors.LiteralOfAnotherType,
                    token.Text,
                    other.DslType,
                    other.Name,
                    // A check has no word for true or false.
                    other.DslType == "Bool"
                        ? $"write check ({other.Name}) or check (!{other.Name})"
                        : ConstraintArguments.HowToWrite(other.DslType)
                );
            }
        }

        void CheckLiteral(string text, PropertyModel target)
        {
            var descriptor = target.DslType switch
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

            if (descriptor == DiagnosticDescriptors.LiteralOfAnotherType)
            {
                ReportAnotherType(text, target);
            }
            else if (descriptor is not null)
            {
                Report(descriptor, text, target.Name);
            }
        }

        void ReportAnotherType(string text, PropertyModel target) =>
            Report(
                DiagnosticDescriptors.LiteralOfAnotherType,
                text,
                target.DslType,
                target.Name,
                Written(target.DslType)
            );

        void Report(DiagnosticDescriptor descriptor, params string[] args) =>
            diagnostics.Add(
                new DiagnosticInfo(
                    descriptor,
                    constraint.Location,
                    new EquatableArray<string>(args)
                )
            );
    }

    // How a literal of the type is written in a constraint, for the diagnostic.
    private static string Written(string dslType) =>
        dslType switch
        {
            "Uuid" => "write a Uuid in quotes",
            "Date" => "write \"yyyy-MM-dd\"",
            "Time" => "write \"HH:mm:ss\"",
            _ => "write a number in the range of the type",
        };

    // Whether the operator next to an operand, past any parentheses, compares by order.
    private static bool IsOrdering(EquatableArray<CheckToken> tokens, int operand, int step)
    {
        var i = operand + step;

        while (
            i >= 0
            && i < tokens.Count
            && tokens[i].Kind is (CheckTokenKind.LParen or CheckTokenKind.RParen)
        )
        {
            i += step;
        }

        return i >= 0 && i < tokens.Count && tokens[i].Text is ("<" or "<=" or ">" or ">=");
    }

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
    private static bool AppliesTo(ConstraintKind kind, string dslType) =>
        kind switch
        {
            ConstraintKind.MaxLength
            or ConstraintKind.MinLength
            or ConstraintKind.Length
            or ConstraintKind.Regex => IsStringType(dslType),
            ConstraintKind.Max
            or ConstraintKind.Min
            or ConstraintKind.MaxExclusive
            or ConstraintKind.MinExclusive
            or ConstraintKind.Range => IsOrderedType(dslType),
            ConstraintKind.Primary => ValueComparison.CanIdentify(dslType),
            // The column starts at 0, which no other type takes on PostgreSQL.
            ConstraintKind.Concurrency => ValueComparison.IsNumber(dslType)
                || ValueComparison.IsText(dslType),
            // CheckMemberRefs looks at the operators of the expression.
            ConstraintKind.Check => true,
            // unique/one_of compare the member's value.
            _ => ValueComparison.IsComparable(dslType),
        };

    private static bool IsStringType(string dsl) => dsl is "String" or "Char";

    private static bool IsOrderedType(string dsl) =>
        dsl
            is "Byte"
                or "Short"
                or "Int"
                or "Long"
                or "Float"
                or "Double"
                or "Decimal"
                or "DateTime"
                or "LocalDateTime"
                or "Date"
                or "Time";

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
