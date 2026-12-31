using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Semantic validation over parsed entities (spec FR-004): every link must target a defined entity
/// (ORM002), reported with the target's source location.
/// </summary>
internal static class SchemaValidator
{
    /// <param name="entities">The entities of one file, which are what is reported on.</param>
    /// <param name="reached">The entities of other files that they reach.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="traits">The traits of the module.</param>
    /// <param name="sessions">The session values of the module (041).</param>
    /// <param name="database">Where the schema has to run (077).</param>
    /// <param name="isEntity">
    /// Whether a name, as the file writes it, is that of an entity of the project; without it, of one that is at hand.
    /// </param>
    /// <param name="isRecord">
    /// Whether a name, as the file writes it, is that of a <c>record</c> of the project; without it, none is known.
    /// </param>
    /// <param name="isView">
    /// Whether a name, as the file writes it, is that of a <c>view</c> of the project (099); without it, none is known.
    /// </param>
    /// <param name="isViewTarget">
    /// The same of what a reference leads to, whose module may have been found already; without it, none does.
    /// </param>
    public static IReadOnlyList<DiagnosticInfo> Validate(
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<EntityModel> reached,
        NamingConvention convention,
        IReadOnlyList<string> traits,
        IReadOnlyList<SessionValueModel> sessions,
        TargetDatabase database,
        System.Func<string, bool>? isEntity = null,
        System.Func<string, bool>? isRecord = null,
        System.Func<string, bool>? isView = null,
        System.Func<ReferenceModel, bool>? isViewTarget = null
    )
    {
        // A view is no target: what refers to one is told so (099).
        List<EntityModel> reachable = [.. entities.Concat(reached).Where(x => !x.IsView)];
        var diagnostics = new List<DiagnosticInfo>();
        var referred = ReferenceTargets.Of(reachable);
        var refused = new RefusedReferences(referred, convention);

        diagnostics.AddRange(
            UndefinedTargets(entities, reachable, traits, isViewTarget ?? (_ => false))
        );

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(entities, x => ConstraintProblems(x, referred, database))
        );

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(
                entities,
                x => FilledMemberRules.Problems(x, sessions, referred, convention)
            )
        );

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(
                entities,
                x => PolicyRules.Problems(x, referred, convention, sessions, database)
            )
        );

        // A policy has a name on PostgreSQL alone (095).
        if (!database.IsSqliteAlone())
        {
            diagnostics.AddRange(PolicyRules.NameClashes(entities, convention));
        }

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(
                entities,
                x => IndexRules.Problems(x, referred, convention, database)
            )
        );

        diagnostics.AddRange(entities.Where(x => !x.IsTemplate).SelectMany(UnusableTypeName));

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(
                entities.Where(x => !x.IsTemplate),
                x => TableShapeRules.Problems(x, database, referred, convention)
            )
        );

        // An abstract entity emits no type; what it declares is a member of each entity that extends it.
        diagnostics.AddRange(
            EntityMemberNames.Problems(entities.Where(x => !x.IsTemplate), referred, convention)
        );

        diagnostics.AddRange(
            CollectionTableRules.Problems(
                entities,
                isEntity ?? (name => reachable.Any(x => x.Name == name)),
                isRecord ?? (_ => false),
                isView ?? (_ => false)
            )
        );

        var collectionTables = entities
            .Where(x => !x.IsTemplate)
            // One whose members share a name is refused whole, and nothing else is said of its table.
            .SelectMany(
                owner =>
                    owner.Collections.Where(x => CollectionTables.RepeatedMember(owner, x) is null),
                CollectionTables.Of
            )
            .ToList();

        diagnostics.AddRange(
            collectionTables
                .SelectMany(x =>
                    ConstraintProblems(x, referred, database)
                        .Concat(TableShapeRules.Problems(x, database, referred, convention))
                )
                .Distinct()
        );

        diagnostics.AddRange(ReferencesToTemplates(entities, reachable));
        diagnostics.AddRange(CollectionRules.Problems(entities, reachable, referred, convention));
        diagnostics.AddRange(ReferencesWithoutHeldKey(entities, referred, convention));

        diagnostics.AddRange(
            UnheldSharedParts(entities.Where(x => !x.IsTemplate), referred, refused, convention)
        );

        diagnostics.AddRange(
            InheritedProblems.ToldOnce(
                entities,
                x =>
                    DeleteRuleRules
                        .Problems(x, referred, convention, database)
                        .Concat(ForeignKeyNameRules.Problems(x, referred, convention))
                        .Concat(CheckTimeRules.Problems(x))
            )
        );

        return diagnostics;
    }

    // A reference that is inherited is in every entity that extends, and is reported once, where it is declared.
    private static IEnumerable<DiagnosticInfo> UndefinedTargets(
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<EntityModel> reachable,
        IReadOnlyList<string> traits,
        System.Func<ReferenceModel, bool> isViewTarget
    ) =>
        entities
            .SelectMany(x => x.References)
            // One that several modules declare is reported as ambiguous (ORM043).
            .Where(x => !x.IsAmbiguous && !reachable.Any(x.Means))
            .Select(x =>
                // A trait that another file declares is no type either.
                traits.Contains(x.TargetEntity)
                    ? EntityKind.Trait.RefusedAsTarget(x)
                : isViewTarget(x) ? ViewTargets.Refused(x)
                : new DiagnosticInfo(
                    DiagnosticDescriptors.UndefinedLinkTarget,
                    x.TargetLocation,
                    new EquatableArray<string>([x.Name, x.TargetAsWritten])
                )
            )
            .Distinct();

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
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<EntityModel> reachable
    )
    {
        var templates = reachable.Where(x => x.IsTemplate).ToList();

        return entities
            .SelectMany(x => x.References)
            .Select(x => (Reference: x, Template: templates.FirstOrDefault(x.Means)))
            .Where(x => x.Template is not null)
            .Select(x => x.Template!.Kind.RefusedAsTarget(x.Reference))
            .Distinct();
    }

    // A reference holds the key of its target, in one column for each part: there is nothing to hold without a key,
    // and some keys lead to no columns. One that is inherited is reported once, where it is declared.
    private static IEnumerable<DiagnosticInfo> ReferencesWithoutHeldKey(
        IReadOnlyList<EntityModel> entities,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        entities
            .SelectMany(entity =>
                EntityColumns
                    .ToOne(entity)
                    .SelectMany(x => Unholdable(entity, x, referred, convention))
            )
            .Distinct();

    // A template has no members to hold the parts with until it is extended. One that is inherited is reported once.
    private static IEnumerable<DiagnosticInfo> UnheldSharedParts(
        IEnumerable<EntityModel> entities,
        ReferenceTargets referred,
        RefusedReferences refused,
        NamingConvention convention
    ) =>
        entities
            .SelectMany(
                EntityColumns.ToOne,
                (entity, reference) => (Entity: entity, Reference: reference)
            )
            .Select(x =>
                RemovedReferenceForm.Diagnose(x.Reference, referred.Target(x.Reference))
                ?? (
                    referred.SharedProblemOf(x.Entity, x.Reference, convention) is { } problem
                    && problem.Kind != SharedProblemKind.ToldByParser
                    && (problem.HoldsColumns || !refused.FollowsFromAnother(x.Entity, x.Reference))
                        ? new DiagnosticInfo(
                            DescriptorOf(problem.Kind),
                            problem.Location,
                            SaidOf(x.Reference, problem)
                        )
                        : null
                )
            )
            .OfType<DiagnosticInfo>()
            .Distinct();

    // What is said of a column type conflict or all-shared @column needs no reference/target prefix.
    private static EquatableArray<string> SaidOf(ReferenceModel reference, SharedProblem problem) =>
        problem.Kind == SharedProblemKind.TwoColumnTypes ? problem.Said
        : problem.Kind == SharedProblemKind.ColumnOnAllShared
            ? new EquatableArray<string>([reference.Name])
        : new EquatableArray<string>([reference.Name, reference.TypeName, .. problem.Said]);

    private static DiagnosticDescriptor DescriptorOf(SharedProblemKind kind) =>
        kind switch
        {
            SharedProblemKind.UnknownPart => DiagnosticDescriptors.UnknownSharedPart,
            SharedProblemKind.UnusablePart => DiagnosticDescriptors.UnusableReferenceKeyPart,
            SharedProblemKind.UnfitMember => DiagnosticDescriptors.UnfitSharedMember,
            SharedProblemKind.NoUnique => DiagnosticDescriptors.SharedPartWithoutUnique,
            SharedProblemKind.AllSharedOptionality =>
                DiagnosticDescriptors.AllSharedReferenceOptionality,
            SharedProblemKind.ColumnOnAllShared => DiagnosticDescriptors.ColumnOnAllSharedReference,
            SharedProblemKind.TwoColumnTypes => DiagnosticDescriptors.ConflictingColumnTypes,
            _ => DiagnosticDescriptors.InvalidReferenceKeyClause,
        };

    // An abstract target is refused for that (ORM096), and a missing one for that (ORM002).
    private static IEnumerable<DiagnosticInfo> Unholdable(
        EntityModel owner,
        ReferenceModel reference,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        if (reference.HasRemovedSharedForm || referred.Target(reference) is not { } target)
        {
            yield break;
        }

        if (reference.HasExplicitKey)
        {
            if (reference.NameOverride is not null && !owner.IsTemplate)
            {
                var ownCount = referred.ColumnsOf(owner, reference, convention).Own().Count;

                if (ownCount > 1)
                {
                    yield return Refused(
                        DiagnosticDescriptors.ColumnOfSeveralColumns,
                        reference,
                        reference.Name,
                        ownCount.ToString(CultureInfo.InvariantCulture),
                        reference.TypeName
                    );
                }
            }

            yield break;
        }

        var key = EntityColumns.KeyNames(target);

        if (key.Count == 0)
        {
            yield return Refused(
                DiagnosticDescriptors.KeylessReference,
                reference,
                reference.Name,
                reference.TargetAsWritten
            );
        }
        else if (key.Count > 1)
        {
            var held = referred.KeyOf(target, convention);
            var named = string.Join(", ", key);

            if (held.Problem == KeyProblem.Cycle)
            {
                yield return Refused(
                    DiagnosticDescriptors.ReferenceToCircularKey,
                    reference,
                    reference.Name,
                    reference.TypeName
                );
            }
            else if (held.Problem != KeyProblem.None)
            {
                yield return Refused(
                    DiagnosticDescriptors.CompositeKeyReference,
                    reference,
                    reference.Name,
                    reference.TypeName,
                    named,
                    WhyNotHeld(held.Problem)
                );
            }
            else if (reference.NameOverride is not null)
            {
                yield return Refused(
                    DiagnosticDescriptors.ColumnOfSeveralColumns,
                    reference,
                    reference.Name,
                    held.Columns.Count.ToString(CultureInfo.InvariantCulture),
                    reference.TypeName
                );
            }
        }
    }

    private static string WhyNotHeld(KeyProblem problem) =>
        problem switch
        {
            KeyProblem.TooWide => $"it comes to more than {KeyColumns.MaxColumns} columns",
            KeyProblem.Unreachable => "a part of it leads to an entity without a primary key",
            _ => "a part of it is no value and no reference of the entity",
        };

    private static DiagnosticInfo Refused(
        DiagnosticDescriptor descriptor,
        ReferenceModel reference,
        params string[] said
    ) => new(descriptor, reference.TargetLocation, new EquatableArray<string>(said));

    /// <summary>Whether a member takes a constraint: its kind, and the values written in it.</summary>
    public static bool Takes(ConstraintModel constraint, PropertyModel member) =>
        AppliesTo(constraint.Kind, GoodbType.From(member.DslType))
        && ArgumentProblems(constraint, member).Count == 0;

    /// <summary>
    /// Whether the entity takes a constraint about its members: the rules of an entity find nothing with it that they
    /// do not find without it. It is judged against what is written before it, so of two that exclude each other the
    /// first is taken. An abstract entity is held to the rules of a table too, as those that extend it will be.
    /// </summary>
    public static bool TakesOverEntity(
        ConstraintModel constraint,
        EntityModel entity,
        IReadOnlyList<EntityModel> entities
    )
    {
        var referred = ReferenceTargets.Of(entities);

        var upToIt = entity with
        {
            Constraints = new EquatableArray<ConstraintModel>([
                .. entity.Constraints.Where(x =>
                    x.Location.TextSpan.Start <= constraint.Location.TextSpan.Start
                ),
            ]),
        };

        var without = upToIt with
        {
            Properties = new EquatableArray<PropertyModel>([
                .. upToIt.Properties.Select(x =>
                    x with
                    {
                        Constraints = Without(x.Constraints, constraint),
                    }
                ),
            ]),
            Constraints = Without(upToIt.Constraints, constraint),
        };

        // Of several keys the rules name the first two, so what another one adds to them cannot be seen.
        if (constraint.Kind == ConstraintKind.Primary && HasKey(without))
        {
            return false;
        }

        // A key is judged as it would be written, whatever the entity holds of the old form. A check stays with the
        // member or the entity that declares it.
        var withIt =
            constraint.Kind == ConstraintKind.Check
                ? upToIt
                : without with
                {
                    Constraints = new EquatableArray<ConstraintModel>([
                        .. without.Constraints,
                        constraint,
                    ]),
                };

        return !OfEntity(withIt, referred).Except(OfEntity(without, referred)).Any();
    }

    private static bool HasKey(EntityModel entity) =>
        entity.Properties.Any(x => x.IsPrimary)
        || entity.Constraints.Any(x => x.Kind == ConstraintKind.Primary && x.Targets.Count > 0);

    private static EquatableArray<ConstraintModel> Without(
        IEnumerable<ConstraintModel> constraints,
        ConstraintModel removed
    ) => new([.. constraints.Where(x => x.Kind != removed.Kind || x.Location != removed.Location)]);

    private static IEnumerable<DiagnosticInfo> OfEntity(
        EntityModel entity,
        ReferenceTargets referred
    ) =>
        ConstraintProblems(entity, referred, TargetDatabase.Every)
            .Concat(FilledMemberRules.Problems(entity, sessions: null, referred))
            .Concat(TableShapeRules.Problems(entity, TargetDatabase.Every, referred));

    // What is wrong with the values written in a constraint of a member, and with what their texts say.
    private static List<DiagnosticInfo> ArgumentProblems(
        ConstraintModel constraint,
        PropertyModel member
    )
    {
        var written = ConstraintArguments
            .ValueProblems(constraint, member)
            .Concat(
                constraint
                    .Args.Select(x =>
                        ConstraintArguments.TextProblem(x, member, constraint.Location)
                    )
                    .OfType<DiagnosticInfo>()
            )
            .ToList();

        // The order of bounds that are not values of the member says nothing.
        return written.Count == 0 && ConstraintArguments.OrderProblem(constraint) is { } reversed
            ? [reversed]
            : written;
    }

    // Feature 012: constraint/annotation semantic checks (ORM030/ORM031/ORM036).
    private static List<DiagnosticInfo> ConstraintProblems(
        EntityModel entity,
        ReferenceTargets referred,
        TargetDatabase database
    )
    {
        var diagnostics = new List<DiagnosticInfo>();

        // Only the types of the members count here, so the convention of the column names does not.
        var members = EntityColumns.ConstraintMembers(entity, referred, NamingConvention.Verbatim);

        // Member-level: type compatibility (ORM030) + member-check member refs (ORM031).
        foreach (var p in entity.Properties)
        {
            foreach (var c in p.Constraints)
            {
                if (OfOneValue(c, entity) is { } collection)
                {
                    diagnostics.Add(collection);
                }
                else if (!AppliesTo(c.Kind, GoodbType.From(p.DslType)))
                {
                    diagnostics.Add(TypeMismatch(c, p));
                }
                else if (ConstraintArguments.ShapeProblem(c) is { } shape)
                {
                    diagnostics.Add(shape);
                }
                else
                {
                    diagnostics.AddRange(ArgumentProblems(c, p));
                }

                if (OfOneValue(c, entity) is null)
                {
                    CheckCondition(c, entity, members, database, diagnostics);
                }
            }
        }

        // Entity-level: the members named (ORM031) + the references of a check.
        foreach (var c in entity.Constraints)
        {
            // What names a collection of values is refused for that alone.
            if (OfOneValue(c, entity) is { } collection)
            {
                diagnostics.Add(collection);

                continue;
            }

            if (ConstraintArguments.ShapeProblem(c) is { } shape)
            {
                diagnostics.Add(shape);
            }

            foreach (var target in c.Targets.Distinct(System.StringComparer.Ordinal))
            {
                var member =
                    members.FirstOrDefault(x => x.Name == target)
                    ?? PartMember(entity, referred, members, target);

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
                        Ignored(c, ReferenceKeyRefusal.Of(entity, referred, member, c.Targets))
                    );
                }
                else if (!AppliesTo(c.Kind, GoodbType.From(member.DslType)))
                {
                    diagnostics.Add(TypeMismatch(c, member));
                }
            }

            CheckCondition(c, entity, members, database, diagnostics);
        }

        return diagnostics;
    }

    // What stands for 'reference.part' among the members that a key may name: the reference, typed as that part, under
    // the whole name. Null when the reference has no such part.
    private static PropertyModel? PartMember(
        EntityModel entity,
        ReferenceTargets referred,
        IReadOnlyList<PropertyModel> members,
        string name
    )
    {
        var reference = EntityColumns
            .ToOne(entity)
            .FirstOrDefault(x => x.Name == PartName.MemberOf(name));

        if (PartName.PartOf(name) is null || reference is null)
        {
            return null;
        }

        var columns = PartName
            .Named(name, referred.ColumnsOf(entity, reference, NamingConvention.Verbatim))
            .ToList();

        if (
            columns.Count == 0
            || members.FirstOrDefault(x => x.Name == reference.Name) is not { } whole
        )
        {
            return null;
        }

        return columns.Count == 1
            ? whole with
            {
                Name = name,
                DslType = columns[0].DslType,
            }
            : whole with
            {
                Name = name,
            };
    }

    // A constraint speaks of one value, and a collection of values is none, whether it is named in the members of a
    // constraint of the entity or in the expression of a check (037).
    private static DiagnosticInfo? OfOneValue(ConstraintModel constraint, EntityModel entity)
    {
        var named = constraint
            .Targets.Concat(
                constraint
                    .Check?.DescendantsAndSelf()
                    .OfType<NameExpression>()
                    .Select(x => x.Segments[0].Text)
                    ?? []
            )
            .FirstOrDefault(x => entity.PlaceOf(x) == CollectionStorage.Column);

        return named is null
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.ConstraintOfOneValue,
                constraint.Location,
                new EquatableArray<string>([
                    RuleNaming.Quoted(constraint.IsNamedAsRule, KindName(constraint.Kind)),
                    named,
                ])
            );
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
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics
    ) =>
        CheckDefinition.Condition(
            constraint,
            entity.Name,
            members,
            NamingConvention.SnakeCase,
            database,
            diagnostics,
            entity
        );

    private static DiagnosticInfo TypeMismatch(ConstraintModel constraint, PropertyModel member) =>
        new(
            DiagnosticDescriptors.ConstraintTypeMismatch,
            constraint.Location,
            new EquatableArray<string>([KindName(constraint.Kind), member.Name, member.TypeName])
        );

    // Type applicability of a constraint kind to a member's GoodbQL value type.
    internal static bool AppliesTo(ConstraintKind kind, GoodbType type) =>
        kind switch
        {
            ConstraintKind.MaxLength or ConstraintKind.MinLength or ConstraintKind.Length =>
                type.IsText || type.IsBinary,
            ConstraintKind.Regex => type.IsText,
            ConstraintKind.OneOf => type.IsComparable && type.HasLiteral,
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
            // unique compares the member's value.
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
