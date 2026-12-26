using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>
/// The one policy of an entity in the database (041): all that it declares and inherits, joined with <c>AND</c>, since
/// PostgreSQL would join separate permissive policies with <c>OR</c>.
/// </summary>
internal static class PolicyDefinition
{
    private const string Suffix = "policy";

    /// <summary>The policy of an entity of a validated schema, or null without one.</summary>
    public static PolicyDef? Of(
        EntityModel entity,
        string table,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        if (entity.Policies.Count == 0)
        {
            return null;
        }

        var conditions = entity
            .Policies.Select(x =>
                Condition(x, entity.Name, members, convention, sessions, [])
                ?? throw new System.InvalidOperationException(
                    $"A policy of entity '{entity.Name}' reached the emitters without a valid condition."
                )
            )
            .ToList();

        var condition =
            conditions.Count == 1
                ? conditions[0]
                : conditions
                    .Select(x => (SqlExpr)new GroupExpr(x))
                    .Aggregate((all, next) => new LogicalExpr(LogicalOperator.And, all, next));

        return new PolicyDef(
            entity.Policies.Select(x => x.SqlName).FirstOrDefault(x => x is not null)
                ?? ConstraintNames.Of(table, Suffix),
            condition,
            entity.Policies.Any(x => x.HoldsEverywhere)
        );
    }

    /// <summary>
    /// The typed condition of one <c>@policy</c>, or <see langword="null"/> after adding to
    /// <paramref name="diagnostics"/> why there is none.
    /// </summary>
    public static SqlExpr? Condition(
        PolicyModel policy,
        string entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (!policy.Condition.DescendantsAndSelf().OfType<SessionExpression>().Any())
        {
            diagnostics.Add(
                Invalid(
                    policy.Location,
                    $"the policy of '{entity}' reads no session value; a session without values could not be "
                        + "refused, so write it with 'session::name', or as a '@check'"
                )
            );

            return null;
        }

        return CheckDefinition.ConditionOfPolicy(
            policy,
            entity,
            members,
            convention,
            value => Read(value, sessions, diagnostics),
            diagnostics
        );
    }

    public static DiagnosticInfo Invalid(LocationInfo location, string message) =>
        new(DiagnosticDescriptors.InvalidPolicy, location, new EquatableArray<string>([message]));

    private static Operand? Read(
        SessionExpression value,
        IReadOnlyList<SessionValueModel> sessions,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (sessions.FirstOrDefault(x => x.Name == value.Name) is not { } declared)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnknownSessionValue,
                    value.Location,
                    new EquatableArray<string>([value.Name, "the module of the schema"])
                )
            );

            return null;
        }

        var type = GoodbType.From(declared.DslType);

        return new Operand(new SessionExpr(declared.Setting, type), type);
    }
}
