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
/// The policies of an entity in the database. All that it declares and inherits without <c>to:</c> is one, joined with
/// <c>AND</c>, since PostgreSQL would join separate permissive policies with <c>OR</c> (041). Each one with
/// <c>to:</c> is a policy of its own, whose rows PostgreSQL adds for its roles (065).
/// </summary>
internal static class PolicyDefinition
{
    private const string Suffix = "policy";

    /// <summary>The policies of an entity of a validated schema, that of every role first.</summary>
    public static EquatableArray<PolicyDef> Of(
        EntityModel entity,
        string table,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        var general = entity.Policies.Where(x => !x.IsOfRoles).ToList();
        var policies = new List<PolicyDef>();

        if (general.Count > 0)
        {
            var conditions = general
                .Select(x => Built(x, entity, members, convention, sessions))
                .ToList();

            var condition =
                conditions.Count == 1
                    ? conditions[0]
                    : conditions
                        .Select(x => (SqlExpr)new GroupExpr(x))
                        .Aggregate((all, next) => new LogicalExpr(LogicalOperator.And, all, next));

            policies.Add(
                new PolicyDef(
                    NameOfGeneral(entity, table),
                    condition,
                    general.Any(x => x.HoldsEverywhere)
                )
                {
                    ReadsValues = true,
                    IsForced = general.Any(x => x.IsForced),
                }
            );
        }

        policies.AddRange(
            entity
                .Policies.Where(x => x.IsOfRoles)
                .Select(x => new PolicyDef(
                    NameOf(x, table),
                    Built(x, entity, members, convention, sessions),
                    HoldsEverywhere: false
                )
                {
                    Roles = x.Roles,
                    Command = x.Command,
                    ReadsValues = Reads(x),
                })
        );

        return new EquatableArray<PolicyDef>([.. policies]);
    }

    /// <summary>The name in the database of the one policy that those without <c>to:</c> are.</summary>
    public static string NameOfGeneral(EntityModel entity, string table) =>
        entity
            .Policies.Where(x => !x.IsOfRoles)
            .Select(x => x.SqlName)
            .FirstOrDefault(x => x is not null)
        ?? ConstraintNames.Of(table, Suffix);

    /// <summary>The name in the database of a policy with <c>to:</c>.</summary>
    public static string NameOf(PolicyModel policy, string table)
    {
        var command = policy.Command is { } one ? "_" + PolicyCommandWords.WordOf(one) : "";

        return policy.SqlName
            ?? ConstraintNames.Of($"{table}_{string.Join("_", policy.Roles)}{command}", Suffix);
    }

    /// <summary>
    /// The policies of the table of a collection of a policed entity (048): a row of it is reached where the row of its
    /// owner is. PostgreSQL asks that under the policies of the owner, so the one of every role says it all. A role
    /// that the owner has a policy of its own for has one here too (065), by which a session without its values is let
    /// through, and only where the owner lets it.
    /// </summary>
    public static EquatableArray<PolicyDef> OfItems(
        EntityModel items,
        TableRef table,
        ForeignKeyDef owner
    )
    {
        var condition = new OwnerRowExpr(owner.References, table, owner.Columns);

        var general = new PolicyDef(
            ConstraintNames.Of(table.Name, Suffix),
            condition,
            items.OwnerPolicies.Any(x => x.HoldsEverywhere)
        )
        {
            ReadsValues = true,
            IsForced = items.OwnerPolicies.Any(x => x.IsForced),
        };

        // One for each set of roles, whatever the number of the policies of the owner that are for it.
        var ofRoles = items
            .OwnerPolicies.Where(x => x.IsOfRoles)
            .GroupBy(x => x.Roles)
            // Sets of other roles may be written the same way, as 'a_b' and 'a, b', and are numbered then.
            .GroupBy(x => string.Join("_", x.Key), System.StringComparer.Ordinal)
            .SelectMany(
                x => x,
                (written, roles) =>
                    (
                        Name: written.Count() == 1
                            ? written.Key
                            : $"{written.Key}_{written.ToList().IndexOf(roles) + 1}",
                        Policies: roles
                    )
            )
            .Select(x => new PolicyDef(
                ConstraintNames.Of($"{table.Name}_{x.Name}", Suffix),
                condition,
                HoldsEverywhere: false
            )
            {
                Roles = x.Policies.Key,
                ReadsValues = x.Policies.All(Reads),
            });

        return new EquatableArray<PolicyDef>([general, .. ofRoles]);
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
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics,
        EntityModel? declaring = null
    )
    {
        if (!policy.IsOfRoles && !Reads(policy))
        {
            diagnostics.Add(
                Invalid(
                    policy.Location,
                    $"the policy of '{entity}' reads no session value; a session without values could not be "
                        + "refused, so write it with 'session::name', as a 'check', or for a role with 'to:'"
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
            database,
            diagnostics,
            declaring
        );
    }

    // A value of a scalar with two bases has no type to judge a condition by (131). The build fails on the scalar, and
    // what is lowered meanwhile reaches no row.
    private static LiteralExpr? NoRow(IReadOnlyList<SessionValueModel> sessions) =>
        sessions.Any(x => x.IsDisputed) ? new LiteralExpr(LiteralKind.Boolean, "false") : null;

    public static DiagnosticInfo Invalid(LocationInfo location, string message) =>
        new(DiagnosticDescriptors.InvalidPolicy, location, new EquatableArray<string>([message]));

    private static bool Reads(PolicyModel policy) =>
        policy.Condition.DescendantsAndSelf().OfType<SessionExpression>().Any();

    private static SqlExpr Built(
        PolicyModel policy,
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
    ) =>
        Condition(policy, entity.Name, members, convention, sessions, TargetDatabase.PostgreSql, [])
        ?? (SqlExpr?)NoRow(sessions)
        ?? throw new System.InvalidOperationException(
            $"A policy of entity '{entity.Name}' reached the emitters without a valid condition."
        );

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
