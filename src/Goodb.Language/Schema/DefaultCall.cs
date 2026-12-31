using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The call that a <c>@default</c> writes (066), held to the declaration that the module of its function has (042, 072).
/// </summary>
/// <param name="Sql">The call, or null when the member has none or the rules refuse it.</param>
/// <param name="Problem">
/// What the rules refuse, as <c>ORM156</c> says it; null when they refuse nothing, or when what is wrong is said of the
/// declaration.
/// </param>
internal sealed record DefaultCall(DatabaseCallExpr? Sql, string? Problem)
{
    private static readonly DefaultCall None = new(null, null);

    /// <param name="member">The member.</param>
    /// <param name="functions">The functions that the module of its entity may call.</param>
    public static DefaultCall Of(PropertyModel member, DeclaredFunctions functions)
    {
        if (member.Default?.Call is not { } call)
        {
            return None;
        }

        var called = CalledFunction.Of(call, functions);

        if (called.Function is not { } function)
        {
            return called.Problem is { } unknown ? Refused(unknown) : None;
        }

        var given = call.Arguments.Cast<LiteralExpression>().ToList();
        var problem = ProblemOfArguments(function, given) ?? ProblemOfResult(function, member);

        if (problem is not null)
        {
            return Refused(problem);
        }

        var arguments = function.Parameters.Zip(given, LiteralArgument.Of);

        return new DefaultCall(
            new DatabaseCallExpr(function, new EquatableArray<SqlExpr>([.. arguments])),
            null
        );
    }

    /// <summary>
    /// Whether the declared result of <paramref name="function"/> fits a member of type
    /// <paramref name="memberType"/> and nullability <paramref name="memberIsNullable"/>.
    /// </summary>
    public static bool FitsResult(
        DatabaseFunction function,
        string memberType,
        bool memberIsNullable
    ) =>
        !function.IsBroken
        && GivesTheType(function, memberType)
        && MayHold(function, memberIsNullable);

    private static DefaultCall Refused(string problem) => new(null, problem);

    private static string? ProblemOfArguments(
        DatabaseFunction function,
        List<LiteralExpression> given
    ) =>
        given.Count != function.Parameters.Count
            ? $"'{function.Name}' takes {function.Parameters.Count} argument(s), and {given.Count} given"
            : function
                .Parameters.Zip(given, (x, y) => LiteralArgument.ProblemOf(function, x, y))
                .FirstOrDefault(x => x is not null);

    private static string? ProblemOfResult(DatabaseFunction function, PropertyModel member) =>
        !GivesTheType(function, member.DslType)
            ? $"'{function.Name}' gives a '{function.ResultType}', and this is a '{member.TypeName}'"
        : !MayHold(function, member.IsNullable)
            ? $"'{function.Name}' may give NULL, and this member is not optional"
        : null;

    private static bool GivesTheType(DatabaseFunction function, string memberType) =>
        function.ResultType == memberType;

    private static bool MayHold(DatabaseFunction function, bool memberIsNullable) =>
        !function.ResultCanBeNull || memberIsNullable;
}
