using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The rules of one schema file over one replayed entity, which live entities are held to at the end of a migration,
/// and what is kept, which is not read again, when it is kept. What is wrong is said, as for a live one, at the last
/// statement that touched the entity.
/// </summary>
internal static class DeclarationRules
{
    // The key of an entity that is read for one member alone, under a name that no migration gives a member.
    private const string UnwrittenKey = "__key";

    /// <summary>What is wrong with the entity, given as much of each of its targets as the rules read.</summary>
    public static List<DiagnosticInfo> ProblemsOf(
        EntityModel entity,
        IReadOnlyList<EntityModel> targets,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions,
        TargetDatabase database
    ) =>
        SchemaValidator
            .Validate([entity, .. targets], [], convention, [], sessions, database)
            .Except(SchemaValidator.Validate([.. targets], [], convention, [], sessions, database))
            .Concat(
                ColumnNameRules.Problems(
                    [entity],
                    ReferenceTargets.Of([entity, .. targets]),
                    convention
                )
            )
            .ToList();

    /// <summary>
    /// What is wrong with the whole of an entity that is about to be kept. It loses its foreign keys, so that nothing is
    /// asked of what they share: the migration may have taken it from the target already.
    /// </summary>
    public static List<DiagnosticInfo> ProblemsOfKept(
        ReplayedDatabase database,
        ReplayedEntity entity
    )
    {
        // The entity comes first. Each says its module, as two of them may have one name (049).
        var placed = database.References.TargetsOf(entity, entity.Model).Entities;
        var targets = placed.Skip(1).Select(x => KeyOnly(x, placed)).ToList();

        return
        [
            .. ProblemsOf(
                    placed[0].WithoutForeignKeys(_ => true),
                    targets,
                    database.Convention,
                    entity.Module.SessionValues,
                    database.Target
                )
                .Where(x => !IsOfSharedParts(x.Descriptor)),
        ];
    }

    private static bool IsOfSharedParts(DiagnosticDescriptor rule) =>
        rule == DiagnosticDescriptors.UnknownSharedPart
        || rule == DiagnosticDescriptors.UnfitSharedMember
        || rule == DiagnosticDescriptors.SharedPartWithoutUnique
        || rule == DiagnosticDescriptors.NoColumnOfItsOwn;

    /// <summary>
    /// What is wrong with a value member that is about to be kept, whose column stays with the 'unique' over it and
    /// its default, the 0 of <c>@concurrency</c> included. Its other constraints and those of the entity that name it
    /// are removed with it, and are not read.
    /// </summary>
    public static List<DiagnosticInfo> ProblemsOfKept(
        EntityModel entity,
        PropertyModel member,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        var staying = member with
        {
            Constraints = new EquatableArray<ConstraintModel>([
                .. member.Constraints.Where(x =>
                    x.Kind is ConstraintKind.Unique or ConstraintKind.Concurrency
                ),
            ]),
        };

        var alone = entity with
        {
            Properties = new EquatableArray<PropertyModel>([PlainKey(UnwrittenKey), staying]),
            References = new EquatableArray<ReferenceModel>([]),
            Constraints = new EquatableArray<ConstraintModel>([]),
            Policies = new EquatableArray<PolicyModel>([]),
            ForeignKeys = new EquatableArray<ForeignKeyModel>([]),
            Indexes = new EquatableArray<IndexModel>([]),
        };

        // Neither has a check, so no database says anything of them alone.
        return ProblemsOf(alone, [], convention, sessions, TargetDatabase.Every);
    }

    /// <summary>
    /// What is wrong with the column of a reference that is about to be kept; what its target has to be is asked where
    /// the column is made.
    /// </summary>
    public static List<DiagnosticInfo> ProblemsOfKept(
        EntityModel entity,
        ReferenceModel member,
        NamingConvention convention
    )
    {
        var alone = entity with
        {
            Properties = new EquatableArray<PropertyModel>([]),
            References = new EquatableArray<ReferenceModel>([member]),
        };

        // Without its target, the one column that a reference has at least.
        return ColumnNameRules
            .FindSystemColumns(alone, ReferenceTargets.Of([alone]), convention)
            .ToList();
    }

    /// <summary>
    /// What the rules of a referring entity read of its target: its name, its key, and the members that
    /// <paramref name="referrers"/> name as shared parts, with the <c>unique</c> over them and the key.
    /// </summary>
    public static EntityModel KeyOnly(EntityModel target, IEnumerable<EntityModel> referrers)
    {
        var key = new HashSet<string>(EntityColumns.KeyMemberNames(target));

        var named = referrers
            .SelectMany(x => x.References)
            .Where(x => x.Means(target))
            .SelectMany(x => x.Shared)
            .Select(x => x.Part);

        key.UnionWith(named);

        // What a '@foreign_key' names, so that it finds its columns and their 'unique' (076).
        key.UnionWith(
            referrers
                .SelectMany(x => x.ForeignKeys)
                .Where(x => x.Means(target))
                .SelectMany(x => x.TargetMembers)
                .Select(x => PartName.MemberOf(x.Name))
        );

        KeepWhatHoldsShared(target, key);

        return target with
        {
            Properties = new EquatableArray<PropertyModel>([
                .. target.Properties.Where(x => key.Contains(x.Name)),
            ]),
            References = new EquatableArray<ReferenceModel>([
                .. target.References.Where(x => key.Contains(x.Name)),
            ]),
            Constraints = new EquatableArray<ConstraintModel>([
                .. target.Constraints.Where(x =>
                    x.Kind == ConstraintKind.Primary
                    || x.Kind == ConstraintKind.Unique
                        && x.Targets.Select(PartName.MemberOf).All(key.Contains)
                ),
            ]),
            Policies = new EquatableArray<PolicyModel>([]),
            ForeignKeys = new EquatableArray<ForeignKeyModel>([]),
            Indexes = new EquatableArray<IndexModel>([]),
        };
    }

    // A reference that stays keeps the members that hold its shared parts, which may be references that share too.
    private static void KeepWhatHoldsShared(EntityModel target, HashSet<string> kept)
    {
        var count = 0;

        while (count != kept.Count)
        {
            count = kept.Count;

            var holders = target
                .References.Where(x => kept.Contains(x.Name))
                .SelectMany(x => x.Shared)
                .Select(x => x.Member)
                .ToList();

            kept.UnionWith(holders);
        }
    }

    /// <summary>A target of which nothing can be said.</summary>
    public static EntityModel WithAPlainKey(EntityModel target) =>
        target with
        {
            Properties = new EquatableArray<PropertyModel>([PlainKey("id")]),
            References = new EquatableArray<ReferenceModel>([]),
            Constraints = new EquatableArray<ConstraintModel>([]),
            Policies = new EquatableArray<PolicyModel>([]),
            ForeignKeys = new EquatableArray<ForeignKeyModel>([]),
            Indexes = new EquatableArray<IndexModel>([]),
        };

    private static PropertyModel PlainKey(string name) =>
        new(name, "Int", "int", IsNullable: false, IsPrimary: true, IsConcurrency: false);
}
