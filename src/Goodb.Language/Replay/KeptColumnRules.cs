using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// What is wrong with a member that a migration writes as a column that the database keeps (116): a schema has its body
/// judged where it is written, and a file of migrations has the type and the expression side by side.
/// </summary>
internal static class KeptColumnRules
{
    /// <summary>
    /// <c>ORM710</c> for each member that is refused. Without <paramref name="functions"/>, one that calls a function of the
    /// database is left to where they are known, as an index is.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        DeclaredFunctions? functions,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var known =
            functions ?? new DeclaredFunctions(entity.Module ?? string.Empty, (_, _) => null);

        foreach (var member in entity.Properties.Where(x => x.Kept is not null))
        {
            var problem =
                ProblemOfPlace(entity, member)
                ?? (
                    functions is null && member.Kept!.Calls.Any(x => x.IsOfTheDatabase)
                        ? null
                        : ProblemOf(entity, member, known, targets, convention, database)
                );

            if (problem is not null)
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.InvalidStoredMember,
                    member.NameLocation,
                    new EquatableArray<string>([$"{entity.Name}.{member.Name}", problem])
                );
            }
        }
    }

    /// <summary>Why the column is not that of its type and of its expression, or null.</summary>
    public static string? ProblemOf(
        EntityModel entity,
        PropertyModel member,
        DeclaredFunctions functions,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var computation = member.Kept!.Expression!;
        var members = EntityColumns.ConstraintMembers(entity, targets, convention);

        if (ReadKeptMember(entity, member) is { } read)
        {
            return $"it reads '{read}', which the database keeps too; write what that one computes in its place";
        }

        if (
            IndexCallRules.ProblemOfColumn(
                entity,
                computation,
                members,
                functions,
                convention,
                database
            ) is
            { } problem
        )
        {
            return problem;
        }

        var computed = IndexedExpression.Of(
            entity,
            computation,
            members,
            functions,
            convention,
            RowValueHolder.Column
        );

        if (computed.Type is { } type && type.Name != member.DslType)
        {
            return $"it computes a {type.Name}, and the member is a {member.DslType}";
        }

        return computed.CanBeNull && !member.IsNullable
            ? $"it may compute no value, so that the member is a '{member.DslType}?'"
            : null;
    }

    /// <summary>The first member that the database computes from <paramref name="read"/>, or null.</summary>
    public static PropertyModel? ComputedFrom(EntityModel entity, string read) =>
        entity.Properties.FirstOrDefault(x => x.Kept is not null && Reads(x, read));

    /// <summary>
    /// Refuses what a statement leaves its entity with, which the table could not be made or altered to where it stands.
    /// </summary>
    public static bool Refuse(
        ReplayedMigration migration,
        ReplayedEntity entity,
        LocationInfo location
    )
    {
        var database = migration.Database;

        return entity.Model.Properties.Any(x => x.Kept is not null)
            && migration.RefuseForEach(
                [
                    .. Problems(
                        entity.Model,
                        database.FunctionsSeenBy(entity.Module),
                        database.References.TargetsOf(entity, entity.Model),
                        database.Convention,
                        database.Target
                    ),
                ],
                location
            );
    }

    private static string? ReadKeptMember(EntityModel entity, PropertyModel member) =>
        entity.Properties.FirstOrDefault(x => x.Kept is not null && Reads(member, x.Name))?.Name;

    private static bool Reads(PropertyModel member, string read) =>
        member.Kept!.NamesRead.Any(x => PartName.MemberOf(x) == read);

    private static string? ProblemOfPlace(EntityModel entity, PropertyModel member)
    {
        if (entity.IsExternal)
        {
            return "something else makes the table of an external entity; leave '@stored' out";
        }

        if (
            member.Default is not null
            || member.IsGenerated
            || member.ColumnType is not null
            || member.Size is not null
            || member.Constraints.Any(x => x.Kind != ConstraintKind.Unique)
        )
        {
            return "a column that the database computes takes '@column(\"…\")', '@unique' and '@index' beside '@stored', and no size";
        }

        var isHeld =
            entity.Constraints.Any(x =>
                x.Kind != ConstraintKind.Unique && MemberDeclarations.Names(x, member.Name)
            )
            || entity.Indexes.Any(x => x.IsNoOverlap && x.NamedMembers.Contains(member.Name))
            || entity.Policies.Any(x =>
                x.Condition.DescendantsAndSelf()
                    .OfType<Expressions.NameExpression>()
                    .Any(y => y.Segments[0].Text == member.Name)
            )
            || entity.References.Any(x => x.KeyParts.Any(y => y.SharedWith == member.Name));

        return isHeld
            ? "no key, 'check', policy, 'no_overlap' or reference of the entity names a member that is computed"
            : null;
    }
}
