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
    public static IReadOnlyList<DiagnosticInfo> Validate(
        IReadOnlyList<EntityModel> entities,
        NamingConvention convention,
        IReadOnlyList<string> traits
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
                    // A trait that another file declares is no type either.
                    diagnostics.Add(
                        traits.Contains(reference.TargetEntity)
                            ? TraitAsType(reference)
                            : new DiagnosticInfo(
                                DiagnosticDescriptors.UndefinedLinkTarget,
                                reference.TargetLocation,
                                new EquatableArray<string>([reference.Name, reference.TypeName])
                            )
                    );
                }
            }
        }

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(entities, x => ConstraintProblems(x, keyTypes))
        );
        diagnostics.AddRange(InheritedProblems.ToldOnce(entities, FilledMemberRules.Problems));
        diagnostics.AddRange(entities.Where(x => !x.IsTemplate).SelectMany(UnusableTypeName));

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(entities.Where(x => !x.IsTemplate), TableShapeRules.Problems)
        );

        // An abstract entity emits no type; what it declares is a member of each entity that extends it.
        diagnostics.AddRange(
            entities
                .Where(x => !x.IsTemplate)
                .SelectMany(x => EntityMemberNames.Problems(x, convention))
        );
        diagnostics.AddRange(ReferencesToTemplates(entities));
        diagnostics.AddRange(CollectionRules.Problems(entities));
        diagnostics.AddRange(ReferencesWithoutOneColumnKey(entities));

        return diagnostics;
    }

    // The entity is a class of its own name, which declares Equals and GetHashCode when it has a key.
    private static IEnumerable<DiagnosticInfo> UnusableTypeName(EntityModel entity)
    {
        var problem =
            !GeneratedName.CanNameType(entity.Name) ? "C# keeps that word for itself"
            : EntityColumns.HasIdentity(entity) && entity.Name is "Equals" or "GetHashCode"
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

    // A template has no table for a column or a collection to point to. A reference that is inherited is reported
    // once, where it is declared.
    private static IEnumerable<DiagnosticInfo> ReferencesToTemplates(
        IReadOnlyList<EntityModel> entities
    )
    {
        var templates = entities
            .Where(x => x.IsTemplate)
            .GroupBy(x => x.Name, System.StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Kind, System.StringComparer.Ordinal);

        return entities
            .SelectMany(x => x.References)
            .Where(x => templates.ContainsKey(x.TargetEntity))
            .Select(x =>
                templates[x.TargetEntity] == EntityKind.Trait
                    ? TraitAsType(x)
                    : new DiagnosticInfo(
                        DiagnosticDescriptors.AbstractReferenceTarget,
                        x.TargetLocation,
                        new EquatableArray<string>([x.Name, x.TypeName])
                    )
            )
            .Distinct();
    }

    private static DiagnosticInfo TraitAsType(ReferenceModel reference) =>
        new(
            DiagnosticDescriptors.TraitAsType,
            reference.TargetLocation,
            new EquatableArray<string>([
                $"Member '{reference.Name}' cannot be of type",
                reference.TypeName,
            ])
        );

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
            !x.IsTemplate && x.Name == reference.TargetEntity
        );

        if (target is null)
        {
            yield break;
        }

        var key = EntityColumns.KeyMemberNames(target);

        if (key.Count > 1)
        {
            yield return HeldByNoColumn(reference, target, key, entities);
        }
        else if (key.Count == 0)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.KeylessReference,
                reference.TargetLocation,
                new EquatableArray<string>([reference.Name, reference.TypeName])
            );
        }
    }

    private static DiagnosticInfo HeldByNoColumn(
        ReferenceModel reference,
        EntityModel target,
        IReadOnlyList<string> key,
        IReadOnlyList<EntityModel> entities
    ) =>
        new(
            DiagnosticDescriptors.CompositeKeyReference,
            reference.TargetLocation,
            new EquatableArray<string>([
                reference.Name,
                reference.TypeName,
                string.Join(", ", key),
                ReferenceKeyAdvice.For(reference, target, entities),
            ])
        );

    // Feature 012: constraint/annotation semantic checks (ORM030/ORM031/ORM036).
    private static List<DiagnosticInfo> ConstraintProblems(
        EntityModel entity,
        IReadOnlyDictionary<string, string> keyTypes
    )
    {
        var diagnostics = new List<DiagnosticInfo>();

        // Only the types of the members count here, so the convention of the column names does not.
        var members = EntityColumns.ConstraintMembers(entity, keyTypes, NamingConvention.Verbatim);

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
                    diagnostics.AddRange(
                        c.Args.Select(x => ConstraintArguments.TextProblem(x, p, c.Location))
                            .OfType<DiagnosticInfo>()
                    );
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

        return diagnostics;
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

    private static DiagnosticInfo TypeMismatch(ConstraintModel constraint, PropertyModel member) =>
        new(
            DiagnosticDescriptors.ConstraintTypeMismatch,
            constraint.Location,
            new EquatableArray<string>([KindName(constraint.Kind), member.Name, member.TypeName])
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
            // It starts at 0 and each update adds 1 to it, which only a number takes.
            ConstraintKind.Concurrency => type.IsNumeric,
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
