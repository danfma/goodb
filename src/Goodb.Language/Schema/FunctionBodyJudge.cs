using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Judges the body of a function that is written in GoodbQL by itself (103): its parameters are values of their types,
/// and what is wrong is told in the body.
/// </summary>
internal static class FunctionBodyJudge
{
    /// <param name="declared">The function, whose declaration was read whole.</param>
    /// <param name="reads">How often each of its names is read.</param>
    /// <param name="project">All that it may call.</param>
    /// <param name="judged">What those that it calls were found to be.</param>
    public static FunctionJudgement Judge(
        FunctionInModule declared,
        IReadOnlyDictionary<string, int> reads,
        ProjectFunctions project,
        System.Func<FunctionInModule, FunctionJudgement> judged
    )
    {
        var function = declared.Function;
        var problems = new List<DiagnosticInfo>();
        var called = new CalledFunctions();

        var scope = new FunctionBodyScope(
            new JudgedBodyScope(function.Name, project.Database, problems),
            new CallSite(function.Name, declared.Module, project, called, judged),
            function,
            function.Parameters.ToDictionary(x => x.Name, ParameterValue),
            problems
        );

        // One that nothing reads is judged too, and as one that is read once.
        var result = scope.Read(
            x => System.Math.Max(1, reads.TryGetValue(x, out var count) ? count : 0),
            function.DeclaredResult is { } written ? GoodbType.From(written.DslType) : null
        );

        if (result is not null && Mismatch(function, result) is { } mismatch)
        {
            problems.Add(mismatch);
        }

        // A form that was removed (105) is told alone: the rest is said of what it is read as.
        if (problems.Any(IsRemovedForm))
        {
            var told = problems.Where(IsRemovedForm).Distinct().ToList();
            problems.Clear();
            problems.AddRange(told);
        }

        // A warning takes no meaning from the calls.
        var isRefused =
            result is null
            || called.AnyWasRefused
            || problems.Any(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

        return new FunctionJudgement(problems)
        {
            IsBroken = isRefused,
            ResultType = isRefused ? null : result?.Type,
            ResultCanBeNull = function.DeclaredResult?.CanBeNull ?? result?.CanBeNull ?? false,
            Reads = reads,
            Unavailable = called.Unavailable,
            Values = [.. Values(function, scope, isRefused ? null : result)],
        };
    }

    private static bool IsRemovedForm(DiagnosticInfo problem) =>
        problem.Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax;

    // A column of no table: no value of it is known, and nothing of it is of one call alone.
    private static Operand ParameterValue(FunctionParameter parameter)
    {
        var type = GoodbType.From(parameter.DslType);

        return new Operand(new ColumnExpr(null, parameter.Name, StoredType.Plain(type)), type)
        {
            Absence = Absence.If(parameter.TakesNull),
        };
    }

    private static DiagnosticInfo? Mismatch(WrittenFunction function, Operand result)
    {
        if (function.DeclaredResult is not { } declared)
        {
            return null;
        }

        if (result.Type != GoodbType.From(declared.DslType))
        {
            return Refused(
                function,
                declared,
                result,
                "declare that type, or leave the type out to have the one of the body"
            );
        }

        return result.CanBeNull && !declared.CanBeNull
            ? Refused(
                function,
                declared,
                result,
                $"give a value for the null with '??', or declare '{declared.DslType}?'"
            )
            : null;
    }

    private static DiagnosticInfo Refused(
        WrittenFunction function,
        DeclaredResult declared,
        Operand result,
        string advice
    ) =>
        new(
            DiagnosticDescriptors.FunctionResultMismatch,
            function.Result!.Location,
            new EquatableArray<string>([
                function.Name,
                TypeOf(declared.DslType, declared.CanBeNull),
                result.TypeDescription,
                advice,
            ])
        );

    private static IEnumerable<DeclaredValue> Values(
        WrittenFunction function,
        FunctionBodyScope scope,
        Operand? result
    )
    {
        foreach (var let in function.Lets)
        {
            if (scope.LetNamed(let.Name) is { } value)
            {
                yield return new DeclaredValue(let.Location, value.TypeDescription);
            }
        }

        var type = function.DeclaredResult is { } declared
            ? TypeOf(declared.DslType, declared.CanBeNull)
            : result?.TypeDescription;

        if (type is not null)
        {
            yield return new DeclaredValue(function.Location, type);
        }
    }

    private static string TypeOf(string type, bool canBeNull) => canBeNull ? type + "?" : type;
}
