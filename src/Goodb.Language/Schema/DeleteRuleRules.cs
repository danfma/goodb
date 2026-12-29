using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Semantic rules for <c>@when_deleted(delete | null | restrict)</c> on to-one references (084, 086): external entities own no
/// managed foreign key (<c>ORM595</c>), <c>null</c> requires an optional reference with none of its own columns in
/// the primary key (<c>ORM596</c>), and <c>null</c> with shared parts requires PostgreSQL alone (<c>ORM597</c>).
/// <c>ORM597</c> is told only of a reference that <c>ORM596</c> has nothing against, by an entity that is not abstract:
/// the key that an abstract one is judged by is that of what extends it, which another file may declare.
/// </summary>
internal static class DeleteRuleRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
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
        var isInKey = ClearedColumnInPrimaryKey(
            entity,
            reference,
            keyMembers,
            keyColumns,
            referred,
            convention
        );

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

        if (isInKey)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidWhenDeletedNull,
                location,
                new EquatableArray<string>([
                    entity.Name,
                    reference.Name,
                    "none of the columns cleared on delete may be in the primary key",
                ])
            );
        }

        var isRefused = reference.IsRequired || isInKey;

        if (
            !isRefused
            && !entity.IsTemplate
            && reference.HasSharedParts
            && !database.IsPostgreSqlAlone()
            && HasValidTarget(reference, referred, convention)
            && SharedNullOnSqlite(entity, reference, location, referred, convention) is { } problem
        )
        {
            yield return problem;
        }
    }

    private static DiagnosticInfo? SharedNullOnSqlite(
        EntityModel entity,
        ReferenceModel reference,
        LocationInfo location,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var columns = referred.ColumnsOf(entity, reference, convention);
        var setNullColumns = ForeignKeys.SetNullColumnsOf(ForeignKeyDeleteRule.Null, columns);

        return setNullColumns.Count == 0
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.SharedWhenDeletedNullOnSqlite,
                location,
                new EquatableArray<string>([
                    entity.Name,
                    reference.Name,
                    string.Join(", ", setNullColumns),
                ])
            );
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

    private static bool ClearedColumnInPrimaryKey(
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
            reference.SharedParts.Select(x => x.Part),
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

        return ForeignKeys
            .ClearedColumnsOf(referred.ColumnsOf(entity, reference, convention))
            .Any(x => keyColumns.Contains(x.Column));
    }

    private static bool HasValidTarget(
        ReferenceModel reference,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        referred.Target(reference) is { } target
        && (
            reference.HasExplicitKey
            || referred.KeyOf(target, convention).Problem == KeyProblem.None
        );
}
