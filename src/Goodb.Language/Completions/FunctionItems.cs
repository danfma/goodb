using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The functions that a text may call.</summary>
internal static class FunctionItems
{
    public static IEnumerable<Completion> Functions(string module, CompletionSubject subject) =>
        Functions(new ExpectedFunction(module), subject);

    public static IEnumerable<Completion> Functions(
        ExpectedFunction expected,
        CompletionSubject subject
    ) =>
        expected.IsOfIndex
            ? subject
                .Entities.Functions.OfModule(expected.Module)
                .Where(TakesMember)
                .Select(x => Called(x, x.Name, subject))
        : expected.Module == NativeFunction.Now.Library ? OfTheLibrary(expected)
        : subject
            .Entities.Functions.OfModule(expected.Module)
            .Where(x => FitsDefault(x, expected.DefaultValueType, expected.IsDefaultNullable))
            .Select(x => Called(x, x.Name, subject));

    // What another module declares is called with its name before it.
    public static IEnumerable<Completion> QualifiedFunctions(CompletionSubject subject) =>
        subject
            .Entities.Functions.OutsideOf(subject.Module)
            .Select(x => Called(x.Function, x.Module + "." + x.Function.Name, subject));

    /// <summary>
    /// The functions whose result a member may take as its <c>@default</c>, of its module and of the others; all of them
    /// where the type of the member is not known.
    /// </summary>
    public static IEnumerable<Completion> FunctionsForDefault(
        ExpectedMemberName expected,
        CompletionSubject subject
    )
    {
        var functions = subject.Entities.Functions;
        var type = expected.DefaultValueType;
        var isNullable = expected.IsDefaultNullable;

        return functions
            .OfModule(subject.Module)
            .Where(x => FitsDefault(x, type, isNullable))
            .Select(x => Called(x, x.Name, subject))
            .Concat(
                functions
                    .OutsideOf(subject.Module)
                    .Where(x => FitsDefault(x.Function, type, isNullable))
                    .Select(x => Called(x.Function, x.Module + "." + x.Function.Name, subject))
            );
    }

    /// <summary>
    /// The functions that are called over a value, of its module and of the others: what an index may call over a member
    /// (101), and what may differ from row to row.
    /// </summary>
    public static IEnumerable<Completion> FunctionsOfAValue(CompletionSubject subject)
    {
        var functions = subject.Entities.Functions;

        return functions
            .OfModule(subject.Module)
            .Where(TakesMember)
            .Select(x => Called(x, x.Name, subject))
            .Concat(
                functions
                    .OutsideOf(subject.Module)
                    .Where(x => TakesMember(x.Function))
                    .Select(x => Called(x.Function, x.Module + "." + x.Function.Name, subject))
            );
    }

    private static IEnumerable<Completion> OfTheLibrary(ExpectedFunction expected) =>
        expected.DefaultValueType is not { } type || FilledMemberRules.TakesTheClock(type)
            ?
            [
                new Completion(NativeFunction.Now.Name, CompletionKind.Function)
                {
                    Written = NativeFunction.Now.Name + "()",
                    ValueType = GoodbType.DateTime,
                },
            ]
            : [];

    // The function of the library of the language, which a value may call wherever it stands in a unit.
    public static Completion LibraryCall() =>
        new(NativeFunction.Now.Library + "::" + NativeFunction.Now.Name, CompletionKind.Function)
        {
            Written = NativeFunction.Now.Call,
            ValueType = GoodbType.DateTime,
        };

    // One without parameters gives every row the same value.
    private static bool TakesMember(DatabaseFunction function) => function.Parameters.Count > 0;

    private static bool FitsDefault(DatabaseFunction function, string? type, bool isNullable) =>
        type is null || DefaultCall.FitsResult(function, type, isNullable);

    private static Completion Called(
        DatabaseFunction function,
        string written,
        CompletionSubject subject
    ) =>
        new(written, CompletionKind.Function)
        {
            Detail = SignatureOf(function),
            Documentation = subject.CommentOf(function.Location),
            Snippet = written + "($0)",
            ValueType = function.ResultType,
        };

    private static string SignatureOf(DatabaseFunction function)
    {
        var parameters = string.Join(
            ", ",
            function.Parameters.Select(x => $"{x.Name}: {x.DslType}{(x.TakesNull ? "?" : "")}")
        );

        var optional = function.ResultCanBeNull ? "?" : string.Empty;

        return $"{function.Name}({parameters}): {function.ResultType}{optional}";
    }
}
