using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which members a schema may have filled by the database or by Goodb (029).</summary>
internal static class FilledMemberRules
{
    /// <summary>
    /// What is wrong with the filled members of an entity. A member is judged where it is declared as well, extended or
    /// not.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="sessions">
    /// The session values of the module; null where only the old forms are judged, which have no session value.
    /// </param>
    /// <param name="referred">The entities that references of the entity may reach, for transitive shared parts.</param>
    /// <param name="convention">The naming convention of the project.</param>
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        IReadOnlyList<SessionValueModel>? sessions,
        ReferenceTargets? referred = null,
        NamingConvention convention = NamingConvention.SnakeCase
    )
    {
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf = referred is null
            ? null
            : r => referred.ColumnsOf(entity, r, convention);

        return entity.Properties.SelectMany(x =>
            Generated(entity, x)
                .Concat(Version(entity, x, columnsOf))
                .Concat(Default(entity, x, sessions ?? [], columnsOf))
        );
    }

    /// <summary>Whether a member of the type may have the clock as its <c>@default</c>.</summary>
    public static bool TakesTheClock(string memberType) =>
        memberType == NativeFunction.Now.Type.Name;

    // SQLite fills no column but the whole key of one integer column.
    private static IEnumerable<DiagnosticInfo> Generated(EntityModel entity, PropertyModel member)
    {
        if (!member.IsGenerated)
        {
            yield break;
        }

        var problem =
            member.DslType is not ("Short" or "Int" or "Long")
                ? $"the database fills only a 'Short', an 'Int' or a 'Long', and this is a '{member.TypeName}'"
            : !entity.IsTemplate && EntityColumns.SingleKey(entity)?.Name != member.Name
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
    private static IEnumerable<DiagnosticInfo> Version(
        EntityModel entity,
        PropertyModel member,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf
    )
    {
        if (!member.IsConcurrency)
        {
            yield break;
        }

        var problem =
            member.IsNullable
                ? "NULL plus 1 is still NULL, so no update would change it; remove the '?'"
            : IsPartOfKey(entity, member, columnsOf) ? "a key does not change"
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
    private static IEnumerable<DiagnosticInfo> Default(
        EntityModel entity,
        PropertyModel member,
        IReadOnlyList<SessionValueModel> sessions,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf
    )
    {
        if (member.Default is not { } value)
        {
            yield break;
        }

        if (value.Session is { } name && sessions.All(x => x.Name != name))
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.UnknownSessionValue,
                value.Location,
                new EquatableArray<string>([name, "the module of the schema"])
            );

            yield break;
        }

        var session = sessions.FirstOrDefault(x => x.Name == value.Session);

        var problem =
            member.IsGenerated ? "the database fills it"
            : member.IsConcurrency ? "it starts at 0 and Goodb counts it"
            : RefusedInKey(entity, member, value, columnsOf) is { } refused ? refused
            // A default takes no conversion: the column holds what the database computes for it.
            : value.IsNow && !TakesTheClock(member.DslType)
                ? $"{NativeFunction.Now.Call} is a '{NativeFunction.Now.Type}', and this is a '{member.TypeName}'"
            : session is not null && !ValueFit.Holds(member.DslType, session.DslType)
                ? $"'session::{session.Name}' is a '{session.DslType}', and this is a '{member.TypeName}'"
            : null;

        if (problem is not null)
        {
            yield return Report(DiagnosticDescriptors.InvalidDefault, entity, member, problem);
        }
        // A call is held to the declaration of its function, once every file is read (ModuleFunctions).
        else if (
            value.Call is null
            && value.Session is null
            && !value.IsNow
            && ConstraintArguments.DefaultProblem(member, value) is { } wrong
        )
        {
            yield return wrong;
        }
    }

    // The parts of a key of several may be of the session (062): the tenant, which every row of a session shares, and even
    // all of them, for the one row that a user has of a table. A function of the database gives each row another value,
    // so the only member of a key may take one (066).
    private static string? RefusedInKey(
        EntityModel entity,
        PropertyModel member,
        MemberDefault value,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf
    )
    {
        if (!IsPartOfKey(entity, member, columnsOf))
        {
            return null;
        }

        // A trait or an abstract entity has no key of its own: each table that takes the member is judged.
        if (value.Call is not null)
        {
            return !entity.IsTemplate && EntityColumns.HasCompositeKey(entity)
                ? "a part of a key of several members takes no function; only the only member of a key does"
                : null;
        }

        return value.Session is null
                ? "a key has no default, but that of a session value on a key of several parts, or that of a function on a key of one"
            : !entity.IsTemplate && !EntityColumns.HasCompositeKey(entity)
                ? "every row that a session inserts would have this one key; only a key of several parts takes a session value"
            : null;
    }

    private static bool IsPartOfKey(
        EntityModel entity,
        PropertyModel member,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf
    ) =>
        member.IsPrimary
        || entity.Constraints.Any(x =>
            x.Kind == ConstraintKind.Primary
            && x.Targets.Any(y => EntityColumns.IsNamedBy(entity, member.Name, y, columnsOf))
        );

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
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
