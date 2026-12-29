using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Semantic rules for <c>@when_deleted(delete | null)</c> on to-one references (084): external entities own no
/// managed foreign key (<c>ORM595</c>), <c>null</c> requires an optional reference with none of its own columns in
/// the primary key (<c>ORM596</c>), and <c>null</c> with shared parts requires PostgreSQL alone (<c>ORM597</c>), which
/// is told only of a reference that <c>ORM596</c> has nothing against.
/// </summary>
internal static class DeleteRuleRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<EntityModel> entities,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var problems = InheritedProblems
            .ToldOnce(entities, x => ProblemsOf(x, referred, convention, database))
            .ToList();

        // Over all the entities: what an abstract one declares may be refused only in the key of one that extends it.
        var refused = new HashSet<LocationInfo?>(
            problems
                .Where(x => x.Descriptor == DiagnosticDescriptors.InvalidWhenDeletedNull)
                .Select(x => x.Location)
        );

        return problems.Where(x =>
            x.Descriptor != DiagnosticDescriptors.SharedWhenDeletedNullOnSqlite
            || !refused.Contains(x.Location)
        );
    }

    private static IEnumerable<DiagnosticInfo> ProblemsOf(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var keyMembers = EntityColumns.KeyNames(entity);
        var keyColumns = PrimaryKeyColumns(entity, referred, convention);

        return EntityColumns
            .ToOne(entity)
            .Where(x => x.DeleteRule != ForeignKeyDeleteRule.None)
            .SelectMany(x =>
                ProblemsOf(entity, x, keyMembers, keyColumns, referred, convention, database)
            );
    }

    private static IEnumerable<DiagnosticInfo> ProblemsOf(
        EntityModel entity,
        ReferenceModel reference,
        IReadOnlyList<string> keyMembers,
        HashSet<string> keyColumns,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var location =
            reference.DeleteRuleLocation ?? reference.NameLocation ?? reference.TargetLocation;

        if (entity.IsExternal)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidWhenDeleted,
                location,
                new EquatableArray<string>([
                    reference.Name,
                    $"external entity '{entity.Name}' has no foreign key managed by Goodb",
                ])
            );

            yield break;
        }

        if (reference.DeleteRule != ForeignKeyDeleteRule.Null)
        {
            yield break;
        }

        foreach (
            var problem in NullProblems(
                entity,
                reference,
                location,
                keyMembers,
                keyColumns,
                referred,
                convention,
                database
            )
        )
        {
            yield return problem;
        }
    }

    private static IEnumerable<DiagnosticInfo> NullProblems(
        EntityModel entity,
        ReferenceModel reference,
        LocationInfo location,
        IReadOnlyList<string> keyMembers,
        HashSet<string> keyColumns,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        if (reference.IsRequired)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidWhenDeletedNull,
                location,
                new EquatableArray<string>([
                    entity.Name,
                    reference.Name,
                    $"the reference must be optional ('{reference.TargetEntity}?')",
                ])
            );
        }

        if (OwnColumnInPrimaryKey(entity, reference, keyMembers, keyColumns, referred, convention))
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidWhenDeletedNull,
                location,
                new EquatableArray<string>([
                    entity.Name,
                    reference.Name,
                    "none of its own columns may be in the primary key",
                ])
            );
        }

        if (
            reference.Shared.Count > 0
            && !database.IsPostgreSqlAlone()
            && (
                !entity.IsTemplate
                || referred.SharedProblemOf(entity, reference, convention) is null
            )
        )
        {
            var own = OwnColumnList(entity, reference, referred, convention);

            yield return new DiagnosticInfo(
                DiagnosticDescriptors.SharedWhenDeletedNullOnSqlite,
                location,
                new EquatableArray<string>([entity.Name, reference.Name, own])
            );
        }
    }

    private static HashSet<string> PrimaryKeyColumns(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        if (entity.IsTemplate)
        {
            return new HashSet<string>(System.StringComparer.Ordinal);
        }

        var key = referred.KeyOf(entity, convention);

        return key.Problem == KeyProblem.None
            ? new HashSet<string>(key.Columns.Select(x => x.Column), System.StringComparer.Ordinal)
            : new HashSet<string>(System.StringComparer.Ordinal);
    }

    private static bool OwnColumnInPrimaryKey(
        EntityModel entity,
        ReferenceModel reference,
        IReadOnlyList<string> keyMembers,
        HashSet<string> keyColumns,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        if (keyMembers.Contains(reference.Name))
        {
            return true;
        }

        var sharedParts = new HashSet<string>(
            reference.Shared.Select(x => x.Part),
            System.StringComparer.Ordinal
        );

        foreach (var member in keyMembers)
        {
            if (
                PartName.MemberOf(member) == reference.Name
                && PartName.PartOf(member) is { } part
                && !sharedParts.Contains(part)
            )
            {
                return true;
            }
        }

        if (keyColumns.Count == 0 || !HasValidTarget(reference, referred, convention))
        {
            return false;
        }

        return referred
            .ColumnsOf(entity, reference, convention)
            .Own()
            .Any(x => keyColumns.Contains(x.Column));
    }

    private static string OwnColumnList(
        EntityModel entity,
        ReferenceModel reference,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        if (!HasValidTarget(reference, referred, convention))
        {
            return reference.Name;
        }

        var own = referred
            .ColumnsOf(entity, reference, convention)
            .Own()
            .Select(x => x.Column)
            .ToList();

        return own.Count > 0 ? string.Join(", ", own) : reference.Name;
    }

    private static bool HasValidTarget(
        ReferenceModel reference,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        referred.Target(reference) is { } target
        && referred.KeyOf(target, convention).Problem == KeyProblem.None;
}
