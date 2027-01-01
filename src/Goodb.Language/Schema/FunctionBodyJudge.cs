using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Judges the body of a function that is written in GoodbQL by itself (103): its parameters are values of their types,
/// and what is wrong is told in the body.
/// </summary>
internal static class FunctionBodyJudge
{
    /// <param name="declared">The function, whose declaration was read whole.</param>
    /// <param name="project">All that it may call.</param>
    /// <param name="rows">The entities, of which a computed member reads a row (106).</param>
    /// <param name="judged">What those that it calls were found to be.</param>
    public static FunctionJudgement Judge(
        FunctionInModule declared,
        ProjectFunctions project,
        ProjectEntities? rows,
        System.Func<FunctionInModule, FunctionJudgement> judged
    )
    {
        var function = declared.Function;
        var problems = new List<DiagnosticInfo>();
        var called = new CalledFunctions();

        var row =
            function.IsOfRows
            && rows is not null
            && project.Written.RowMembers.OwnerOf(declared) is { } owner
                ? RowOf(declared, owner, rows, judged, called, problems)
                : null;

        var scope = new FunctionBodyScope(
            row ?? new JudgedBodyScope(function.Name, project.Database, problems),
            new CallSite(function.Name, declared.Module, project, called, judged),
            function,
            function.Parameters.ToDictionary(x => x.Name, x => ParameterValue(x, function)),
            problems
        );

        // One that nothing reads is judged too, and how often one is read changes nothing of what it is.
        var result = scope.Read(
            _ => 1,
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
            IsResultShownToBeThere = result?.Absence.IsShownNotToBe ?? false,
            IsMissingWithThis =
                result is not null
                && MissingValues.Follow(
                    result.Sql,
                    function.IsOfRows ? null : WrittenFunction.This
                ),
            Absences = row?.Absences ?? new Dictionary<LocationInfo, Absence>(),
            AsksOfNoValues =
                result is not null
                && SqlInspect.Any(result.Sql, static x => x is InExpr { Items.Count: 0 }),
            Members = called.Members,
            Unavailable = called.Unavailable,
            Values = [.. Values(function, scope, isRefused ? null : result)],
        };
    }

    // The row is read as the one of a query is, by the alias 'this'.
    private static JudgedRowScope RowOf(
        FunctionInModule declared,
        ProjectEntity owner,
        ProjectEntities rows,
        System.Func<FunctionInModule, FunctionJudgement> judged,
        CalledFunctions called,
        List<DiagnosticInfo> problems
    )
    {
        var function = declared.Function;

        var unit = new UnitContext(
            function.Name,
            WrittenFunction.This,
            owner.SeenFrom(unitNamespace: string.Empty),
            new EquatableArray<QueryParameter>([]),
            new EntityCatalog(rows, unitNamespace: string.Empty),
            rows.Settings.Naming,
            declared.Module,
            called
        )
        {
            Names = rows.Names,
            JudgedSoFar = judged,
        };

        return new JudgedRowScope(
            function,
            new UnitScope(unit, problems),
            rows.Settings.Database,
            problems
        );
    }

    private static bool IsRemovedForm(DiagnosticInfo problem) =>
        problem.Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax;

    // A column of no table: no value of it is known, and nothing of it is of one call alone.
    private static Operand ParameterValue(FunctionParameter parameter, WrittenFunction function)
    {
        var type = GoodbType.From(parameter.DslType);

        return new Operand(new ColumnExpr(null, parameter.Name, StoredType.Plain(type)), type)
        {
            Absence = Absence.If(parameter.TakesNull),
            Scalar = function.Extends?.Scalar,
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
                function.Title,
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
