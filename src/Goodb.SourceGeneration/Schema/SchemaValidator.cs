using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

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
        return diagnostics;
    }

    // Feature 012 (ORM032): explicit `name:` constraint names must be unique within the module.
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

    // Feature 012: constraint semantic checks (ORM030/ORM031/ORM036).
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
                if (!AppliesTo(c.Kind, p.DslType))
                {
                    diagnostics.Add(TypeMismatch(c, p));
                }

                CheckMemberRefs(c, entity.Name, members, diagnostics);
                CheckMixedTypes(c, entity.Name, members, diagnostics);
                CheckLiterals(c, p, members, diagnostics);
            }
        }

        // Entity-level: the members named (ORM031) + the references of a check.
        foreach (var c in entity.Constraints)
        {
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
                        new DiagnosticInfo(
                            DiagnosticDescriptors.InvalidAnnotationOrTarget,
                            c.Location,
                            new EquatableArray<string>([
                                $"reference '{target}' cannot be in this key of '{entity.Name}': "
                                    + "a key takes required references, along with another member",
                            ])
                        )
                    );
                }
                else if (!AppliesTo(c.Kind, member.DslType))
                {
                    diagnostics.Add(TypeMismatch(c, member));
                }
            }

            CheckMemberRefs(c, entity.Name, members, diagnostics);
            CheckMixedTypes(c, entity.Name, members, diagnostics);
            CheckLiterals(c, member: null, members, diagnostics);
        }
    }

    // A key of one reference would give the entity no key that another could refer to.
    private static bool CanBePartOfKey(
        EntityModel entity,
        PropertyModel member,
        EquatableArray<string> targets
    ) =>
        entity.Properties.Any(x => x.Name == member.Name)
        || (targets.Distinct(System.StringComparer.Ordinal).Skip(1).Any() && !member.IsNullable);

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

    // A check does not compare an instant with a wall-clock time.
    private static void CheckMixedTypes(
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

            if (
                left is null
                || right is null
                || !ValueComparison.Mixes(left.DslType, right.DslType)
            )
            {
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

    // A literal that bounds a date and time or a Decimal, as an argument or in a check, has to be one.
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

            if (members.FirstOrDefault(x => x.Name == compared) is { } other)
            {
                CheckLiteral(token.Text, other);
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
                "Uuid" when !UuidLiteral.TryParse(text, out _) =>
                    DiagnosticDescriptors.LiteralOfAnotherType,
                _ => null,
            };

            if (descriptor is not null)
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        descriptor,
                        constraint.Location,
                        new EquatableArray<string>(
                            descriptor == DiagnosticDescriptors.LiteralOfAnotherType
                                ? [text, target.DslType, target.Name, "write a Uuid in quotes"]
                                : [text, target.Name]
                        )
                    )
                );
            }
        }
    }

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
            ConstraintKind.Primary or ConstraintKind.Concurrency => ValueComparison.CanIdentify(
                dslType
            ),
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
