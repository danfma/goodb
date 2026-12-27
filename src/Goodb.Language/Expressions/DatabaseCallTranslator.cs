using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Where a call is written: the unit, its module and the functions of the project.</summary>
internal sealed record CallSite(
    string Unit,
    string Module,
    ProjectFunctions Functions,
    CalledFunctions Called
);

/// <summary>Holds a call of a function of the database to its declaration, and turns it into SQL (042).</summary>
internal sealed class DatabaseCallTranslator(
    PredicateScope scope,
    PredicateTranslator translator,
    CallSite site
)
{
    public Operand? Translate(FunctionExpression call)
    {
        if (Resolve(call) is not { } function)
        {
            return null;
        }

        var written = call.Written;

        if (call.Arguments.Count != function.Parameters.Count)
        {
            Refuse(
                call.Location,
                written,
                $"it takes {Count(function.Parameters.Count)}, and {call.Arguments.Count} {(call.Arguments.Count == 1 ? "is" : "are")} given"
            );

            return null;
        }

        var arguments = call
            .Arguments.Select((x, i) => Argument(x, function.Parameters[i], written))
            .ToList();

        if (arguments.Any(x => x is null))
        {
            return null;
        }

        site.Called.Add(function, written);

        var sql = new DatabaseCallExpr(
            function,
            new EquatableArray<SqlExpr>([.. arguments.Select(x => x!.Sql)])
        );

        return new Operand(sql, GoodbType.From(function.ResultType))
        {
            Absence = function.ResultCanBeNull
                ? arguments.Aggregate(Absence.Possible, (absence, x) => absence | x!.Absence)
                : Absence.None,
        };
    }

    // Null without a word for a declaration that was refused.
    private DatabaseFunction? Resolve(FunctionExpression call)
    {
        var module = call.Library ?? site.Module;

        if (site.Functions.Find(module, call.Name) is { } function)
        {
            if (!function.IsBroken)
            {
                return function;
            }

            site.Called.AddRefused();

            return null;
        }

        var elsewhere = site.Functions.ModulesDeclaring(call.Name);

        var advice =
            elsewhere.Count > 0 ? $"; write '{elsewhere[0]}::{call.Name}(…)'"
            : call.Name == NativeFunction.Now.Name ? $"; the clock is {NativeFunction.Now.Call}"
            : string.Empty;

        scope.Report(
            DiagnosticDescriptors.UnknownFunction,
            call.Location,
            site.Unit,
            call.Written,
            advice
        );

        return null;
    }

    private Operand? Argument(Expression argument, FunctionParameter parameter, string function)
    {
        var type = GoodbType.From(parameter.DslType);
        var operand = Value(argument, type);

        if (operand is null)
        {
            return null;
        }

        if (operand.Type.MixesInstantWith(type))
        {
            scope.Mixed(
                operand,
                new Operand(operand.Sql, type) { Input = parameter.Name },
                argument.Location
            );

            return null;
        }

        if (!operand.Type.ConvertsTo(type))
        {
            Refuse(
                argument.Location,
                function,
                $"'{parameter.Name}' is a {parameter.DslType} and this value is a {operand.TypeName}, which C# does not convert without a cast"
            );

            return null;
        }

        if (operand.CanBeNull && !parameter.TakesNull)
        {
            Refuse(
                argument.Location,
                function,
                $"'{parameter.Name}' takes no null, and this value can be null; give one for it with '??'"
            );

            return null;
        }

        return operand with
        {
            Sql = ArithmeticTranslator.Widened(operand, type),
        };
    }

    private Operand? Value(Expression argument, GoodbType type) =>
        ValueCollectionType.Of(type.Name) is { Kind: ReferenceKind.List } list
        && argument.Unwrapped is ParameterExpression parameter
        && scope.IsListOf(parameter.Name, list.Element)
            ? ListOfTheUnit(parameter, type)
            : translator.Value(argument, type);

    // Elsewhere it is read after 'in' alone, and here as the collection that the function takes.
    private Operand? ListOfTheUnit(ParameterExpression parameter, GoodbType type) =>
        scope.ListParameter(parameter) is { } values ? values with { Type = type } : null;

    private void Refuse(LocationInfo location, string function, string problem) =>
        scope.Report(
            DiagnosticDescriptors.FunctionArguments,
            location,
            site.Unit,
            function,
            problem
        );

    private static string Count(int count) => count == 1 ? "1 argument" : $"{count} arguments";
}
