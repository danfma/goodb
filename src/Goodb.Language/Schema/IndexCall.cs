using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The call that a member of an index writes (101), held to the declaration of its function as the call of a unit is
/// (042). A member that the entity lacks, or that is no value, is told of by <see cref="IndexRules"/>.
/// </summary>
/// <param name="Expression">What the index is over, or null when the rules refuse the call.</param>
/// <param name="Problem">Why they do; null when they do not, or when what is wrong is said of something else.</param>
internal sealed record IndexCall(IndexExpression? Expression, string? Problem)
{
    private static readonly IndexCall Untold = new(null, null);

    /// <param name="entity">The entity of the index.</param>
    /// <param name="call">The call.</param>
    /// <param name="functions">The functions that the module of the entity may call.</param>
    /// <param name="convention">How the project names its columns.</param>
    public static IndexCall Of(
        EntityModel entity,
        FunctionExpression call,
        DeclaredFunctions functions,
        NamingConvention convention
    )
    {
        if (!call.IsOfTheDatabase)
        {
            return OfLanguage(entity, call, convention);
        }

        var called = CalledFunction.Of(call, functions);

        if (called.Function is not { } function)
        {
            return called.Problem is { } unknown ? Refused(unknown) : Untold;
        }

        if (call.Arguments.Count != function.Parameters.Count)
        {
            return Refused(
                $"'{function.Name}' takes {function.Parameters.Count} argument(s), and {call.Arguments.Count} given"
            );
        }

        var arguments = new List<SqlExpr>();
        var columns = new List<string>();

        foreach (
            var (argument, parameter) in call.Arguments.Zip(function.Parameters, (x, y) => (x, y))
        )
        {
            if (argument is LiteralExpression literal)
            {
                if (LiteralArgument.ProblemOf(function, parameter, literal) is { } wrong)
                {
                    return Refused(wrong);
                }

                arguments.Add(LiteralArgument.Of(parameter, literal));

                continue;
            }

            var name = ((NameExpression)argument).Path;

            if (entity.Properties.FirstOrDefault(x => x.Name == name) is not { } member)
            {
                return Untold;
            }

            if (ProblemOf(function, parameter, member) is { } problem)
            {
                return Refused(problem);
            }

            var column = EntityColumns.ValueColumn(member, convention);
            var type = GoodbType.From(parameter.DslType);

            arguments.Add(
                ArithmeticTranslator.Widened(
                    new Operand(
                        new ColumnExpr(null, column, member.Stored),
                        GoodbType.From(member.DslType)
                    ),
                    type
                )
            );

            columns.Add(column);
        }

        return new IndexCall(
            new IndexExpression(
                new DatabaseCallExpr(function, new EquatableArray<SqlExpr>([.. arguments])),
                IndexMember.TextOf(call),
                new EquatableArray<string>([.. columns.Distinct()])
            ),
            null
        );
    }

    // One of the language (105), which is over one member and gives what a query reads.
    private static IndexCall OfLanguage(
        EntityModel entity,
        FunctionExpression call,
        NamingConvention convention
    )
    {
        if (LanguageFunctions.Find(call.Name) is not { } function)
        {
            return Refused(LanguageFunctions.Unknown(call.Name));
        }

        if (function == LanguageFunctions.InstantOfPlace)
        {
            return Refused(ReasonsOfNoCall.RulesOfZonesChange(call.Written));
        }

        if (function is not { MayBeIndexKey: true, Text: { } text })
        {
            var names = LanguageFunctions
                .All.Where(x => x.MayBeIndexKey)
                .Select(x => $"'{x.Name}'");

            return Refused(
                $"an index is not over '{call.Written}'; of the functions of the language it takes {string.Join(", ", names)}"
            );
        }

        if (call.Arguments.Count != 1)
        {
            return Refused(
                $"'{call.Written}' takes 1 argument(s), and {call.Arguments.Count} given"
            );
        }

        // That it names no member is said of every call.
        if (
            call.Arguments[0] is not NameExpression name
            || entity.Properties.FirstOrDefault(x => x.Name == name.Path) is not { } member
        )
        {
            return Untold;
        }

        var type = GoodbType.From(member.DslType);
        var isLength = function == LanguageFunctions.Length;

        if (type != GoodbType.String && !(isLength && type.IsBinary))
        {
            var taken = isLength ? "a String or a Bytes" : "a String";

            return Refused(
                $"'{call.Written}' takes {taken}, and '{member.Name}' is a {member.TypeName}"
            );
        }

        var column = EntityColumns.ValueColumn(member, convention);

        return new IndexCall(
            new IndexExpression(
                new TextFunctionExpr(
                    type.IsBinary ? TextFunction.ByteLength : text,
                    new ColumnExpr(null, column, member.Stored)
                ),
                IndexMember.TextOf(call with { IsNamedAlone = false }),
                new EquatableArray<string>([column])
            ),
            null
        );
    }

    private static string? ProblemOf(
        DatabaseFunction function,
        FunctionParameter parameter,
        PropertyModel member
    ) =>
        !GoodbType.From(member.DslType).ConvertsTo(GoodbType.From(parameter.DslType))
            ? $"'{parameter.Name}' of '{function.Name}' is a {parameter.DslType}, and '{member.Name}' is a {member.TypeName}"
        : member.IsNullable && !parameter.TakesNull
            ? $"'{parameter.Name}' of '{function.Name}' takes no null, and '{member.Name}' is optional; declare '{parameter.Name}: {parameter.DslType}?' if the function takes one"
        : null;

    private static IndexCall Refused(string problem) => new(null, problem);
}
