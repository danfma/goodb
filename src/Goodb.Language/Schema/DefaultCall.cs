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

        var module = member.Default.FunctionModule(functions.Module);
        var declared = functions.Find(module, call.Name);

        // The clock is asked for as a function of a database would be.
        if (declared is null && call.Name == NativeFunction.Now.Name)
        {
            // The module of a call without '::' may be one that the composition gave it, which nobody wrote.
            var written = call.UsesColons ? call.Written : call.Name;

            return Refused($"'{written}' does not exist; the clock is {NativeFunction.Now.Call}");
        }

        // 'postgres' and 'sqlite' name a database, which no module is.
        if (call.UsesColons && DatabaseName.Named(call.Library!) is not null)
        {
            return Refused(
                $"declare 'function {call.Name}(…): … = {call.Library}::\"{call.Name}\";' in the module, and write '{call.Name}(…)'"
            );
        }

        if (call.UsesColons)
        {
            return Refused(
                $"write '{call.Library}.{call.Name}(…)'; '::' is not written before the module of a function"
            );
        }

        if (declared is not { } function)
        {
            return Refused($"'{call.Name}' is not declared as a function of module '{module}'");
        }

        if (function.IsBroken)
        {
            return None;
        }

        var holders = function
            .Parameters.Zip(call.Arguments.Cast<LiteralExpression>(), Holding)
            .ToList();

        var problem =
            ProblemOfArguments(function, call.Arguments.Count, holders)
            ?? ProblemOfResult(function, member);

        if (problem is not null)
        {
            return Refused(problem);
        }

        // As the literal '@default' of a member of the type of the parameter is written.
        var arguments = holders.Select(x => (SqlExpr)new FilledExpr(ColumnDefaults.Of(x)!));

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
        int given,
        IReadOnlyList<PropertyModel> holders
    )
    {
        if (given != function.Parameters.Count)
        {
            return $"'{function.Name}' takes {function.Parameters.Count} argument(s), and {given} given";
        }

        var wrong = holders.FirstOrDefault(x =>
            ConstraintArguments.DefaultProblem(x, x.Default!) is not null
        );

        return wrong is null
            ? null
            : $"'{wrong.Name}' of '{function.Name}' is a {wrong.DslType}, and '{wrong.Default!.Text}' is not written as one";
    }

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

    // A member of the type of the parameter, whose '@default' is the literal given to it.
    private static PropertyModel Holding(FunctionParameter parameter, LiteralExpression literal) =>
        new(
            parameter.Name,
            parameter.DslType,
            parameter.DslType,
            IsNullable: false,
            IsPrimary: false,
            IsConcurrency: false
        )
        {
            Default = new MemberDefault(
                literal.Text,
                literal.Kind == LiteralKind.Text,
                IsNow: false,
                literal.Location
            ),
        };
}
