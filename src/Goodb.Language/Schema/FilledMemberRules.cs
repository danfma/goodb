using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which members a schema may have filled by the database or by Goodb (029).</summary>
internal static class FilledMemberRules
{
    /// <summary>
    /// What is wrong with the filled members of a schema. A member is judged where it is declared as well, extended or
    /// not, and what is wrong with it is told once: at its location, not once for each entity that extends it.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(IReadOnlyList<EntityModel> entities) =>
        entities
            .OrderByDescending(x => x.IsAbstract)
            .SelectMany(Problems)
            .GroupBy(x => (x.Descriptor, x.Location))
            .Select(x => x.First());

    private static IEnumerable<DiagnosticInfo> Problems(EntityModel entity) =>
        entity.Properties.SelectMany(x =>
            Generated(entity, x).Concat(Version(entity, x)).Concat(Default(entity, x))
        );

    // SQLite fills no column but the whole key of one integer column.
    private static IEnumerable<DiagnosticInfo> Generated(EntityModel entity, PropertyModel member)
    {
        if (!member.IsGenerated)
        {
            yield break;
        }

        var problem =
            member.DslType is not ("Short" or "Int" or "Long")
                ? $"the database fills only a 'Short', an 'Int' or a 'Long', and this is a '{member.DslType}'"
            : !entity.IsAbstract && EntityColumns.SingleKey(entity)?.Name != member.Name
                ? "the database fills only a member that alone is the primary key"
            : member.IsNullable ? "a key that the database fills is never missing; remove the '?'"
            : member.IsConcurrency ? "a '@concurrency' member is filled by Goodb"
            : null;

        if (problem is not null)
        {
            yield return Report(
                DiagnosticDescriptors.InvalidGeneratedMember,
                entity,
                member,
                problem
            );
        }
    }

    // Each update adds one to it, which has to change it.
    private static IEnumerable<DiagnosticInfo> Version(EntityModel entity, PropertyModel member)
    {
        if (!member.IsConcurrency)
        {
            yield break;
        }

        var problem =
            member.IsNullable
                ? "NULL plus 1 is still NULL, so no update would change it; remove the '?'"
            : IsPartOfKey(entity, member) ? "a key does not change"
            : null;

        if (problem is not null)
        {
            yield return Report(
                DiagnosticDescriptors.InvalidConcurrencyMember,
                entity,
                member,
                problem
            );
        }
    }

    // A key, a number that the database makes and a version each have a value of their own.
    private static IEnumerable<DiagnosticInfo> Default(EntityModel entity, PropertyModel member)
    {
        if (member.Default is not { } value)
        {
            yield break;
        }

        var problem =
            member.IsGenerated ? "the database fills it"
            : member.IsConcurrency ? "it starts at 0 and Goodb counts it"
            : IsPartOfKey(entity, member) ? "a key has no default"
            : value.IsNow && member.DslType != "DateTime"
                ? $"std::now() is a 'DateTime', and this is a '{member.DslType}'"
            : null;

        if (problem is not null)
        {
            yield return Report(DiagnosticDescriptors.InvalidDefault, entity, member, problem);
        }
        else if (!value.IsNow && ConstraintArguments.DefaultProblem(member, value) is { } wrong)
        {
            yield return wrong;
        }
    }

    private static bool IsPartOfKey(EntityModel entity, PropertyModel member) =>
        member.IsPrimary
        || entity.Constraints.Any(x =>
            x.Kind == ConstraintKind.Primary && x.Targets.Contains(member.Name)
        );

    private static DiagnosticInfo Report(
        Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor,
        EntityModel entity,
        PropertyModel member,
        string problem
    ) =>
        new(
            descriptor,
            member.NameLocation!,
            new EquatableArray<string>([entity.Name, member.Name, problem])
        );
}
