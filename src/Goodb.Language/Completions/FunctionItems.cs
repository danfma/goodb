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
    /// <summary>The functions of the module that a value may call, those that are written in GoodbQL included.</summary>
    public static IEnumerable<Completion> Functions(string module, CompletionSubject subject) =>
        Functions(new ExpectedFunction(module), subject)
            .Concat(
                subject
                    .Entities.Functions.Written.Functions.Where(x => x.Module == module)
                    .Select(x => Called(x, x.Function.Name, subject))
            );

    public static IEnumerable<Completion> Functions(
        ExpectedFunction expected,
        CompletionSubject subject
    ) =>
        expected.Module == LanguageFunctions.Library ? AfterTheLibrary(expected)
        : expected.IsOfIndex
            ? subject
                .Entities.Functions.OfModule(expected.Module)
                .Where(TakesMember)
                .Select(x => Called(x, x.Name, subject))
        : subject
            .Entities.Functions.OfModule(expected.Module)
            .Where(x => FitsDefault(x, expected.DefaultValueType, expected.IsDefaultNullable))
            .Select(x => Called(x, x.Name, subject));

    /// <summary>
    /// The functions of the language that a <c>check</c> calls (124): the durations beside an instant (126), and the others
    /// everywhere else.
    /// </summary>
    public static IEnumerable<Completion> OfACheck(
        ExpectedCheckFunction expected,
        CompletionSubject subject
    )
    {
        var movesAnInstant = MovedInstant.Is(
            expected.AddedTo,
            expected.Entity,
            expected.ScalarType,
            subject
        );

        bool IsOffered(LanguageFunction x) =>
            x.IsTakenInCheck && x.Duration is not null == movesAnInstant;

        var functions = expected.IsAfterPrefix
            ? LanguageFunctions.All.Where(IsOffered).Select(x => Called(x, x.Name))
            : OfTheLanguage(subject, IsOffered);

        // A duration is no value of an argument, and stands there only beside an instant.
        return movesAnInstant
            ? functions
            : functions.Where(x => ArgumentFit.InACheck(expected.ArgumentType, x));
    }

    /// <summary>The functions that give nothing, whose call is a command of a mutation (110).</summary>
    public static IEnumerable<Completion> Commands(CompletionSubject subject) =>
        subject
            .Entities.Functions.OfModule(subject.Module)
            .Where(x => x.GivesNothing)
            .Select(x => Called(x, x.Name, subject))
            .Concat(
                subject
                    .Entities.Functions.OutsideOf(subject.Module)
                    .Where(x => x.Function.GivesNothing)
                    .Select(x => Called(x.Function, x.Module + "." + x.Function.Name, subject))
            );

    // What another module declares is called with its name before it.
    public static IEnumerable<Completion> QualifiedFunctions(CompletionSubject subject) =>
        subject
            .Entities.Functions.OutsideOf(subject.Module)
            .Where(x => !x.Function.GivesNothing)
            .Select(x => Called(x.Function, x.Module + "." + x.Function.Name, subject))
            .Concat(
                subject
                    .Entities.Functions.Written.Functions.Where(x => x.Module != subject.Module)
                    .Select(x => Called(x, x.Module + "." + x.Function.Name, subject))
            );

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
    /// The functions that may give each row a value of its own, those that are written in GoodbQL included (103).
    /// </summary>
    public static IEnumerable<Completion> FunctionsThatVaryByRow(CompletionSubject subject) =>
        FunctionsOfAValue(subject)
            .Concat(OfTheLanguage(subject, x => x.Parameters.Count > 0 && x.Duration is null))
            .Concat(
                subject
                    .Entities.Functions.Written.Functions.Where(x =>
                        x.Function.Parameters.Count > 0
                    )
                    .Select(x =>
                        Called(
                            x,
                            x.Module == subject.Module
                                ? x.Function.Name
                                : x.Module + "." + x.Function.Name,
                            subject
                        )
                    )
            );

    /// <summary>
    /// The functions of the database that are called over a value, of its module and of the others: what an index may
    /// call over a member (101).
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

    // What may follow 'std.': the clock in a default, what may be a key in an index, and each of them in a unit.
    private static IEnumerable<Completion> AfterTheLibrary(ExpectedFunction expected) =>
        LanguageFunctions
            .All.Where(x =>
                expected.IsOfIndex
                    ? x.MayBeIndexKey
                    : !expected.IsOfDefault
                        || (
                            x == LanguageFunctions.Now
                            && (
                                expected.DefaultValueType is not { } type
                                || FilledMemberRules.TakesTheClock(type)
                            )
                        )
            )
            .Select(x => Called(x, x.Name));

    /// <summary>
    /// The functions of the language (105), each after <c>std.</c> where the module declares one of its name.
    /// </summary>
    /// <param name="subject">What the completion is about.</param>
    /// <param name="which">Those of them that may stand there.</param>
    public static IEnumerable<Completion> OfTheLanguage(
        CompletionSubject subject,
        System.Func<LanguageFunction, bool> which
    )
    {
        var functions = subject.Entities.Functions;

        var hidden = new HashSet<string>(
            functions
                .OfModule(subject.Module)
                .Select(x => x.Name)
                .Concat(
                    functions
                        .Written.Functions.Where(x => x.Module == subject.Module)
                        .Select(x => x.Function.Name)
                ),
            System.StringComparer.Ordinal
        );

        return LanguageFunctions
            .All.Where(which)
            .Select(x => Called(x, hidden.Contains(x.Name) ? x.Qualified : x.Name));
    }

    private static Completion Called(LanguageFunction function, string written)
    {
        var takesNothing = function.Parameters.Count == 0;

        return new Completion(written, CompletionKind.Function)
        {
            Detail = function.Signature,
            Documentation = function.Summary,
            Written = takesNothing ? written + "()" : null,
            Snippet = takesNothing ? null : written + "($0)",
            ValueType = function.Result.Name,
        };
    }

    // One without parameters gives every row the same value.
    private static bool TakesMember(DatabaseFunction function) =>
        function is { GivesNothing: false, Parameters.Count: > 0 };

    private static bool FitsDefault(DatabaseFunction function, string? type, bool isNullable) =>
        !function.GivesNothing
        && (type is null || DefaultCall.FitsResult(function, type, isNullable));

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
            ValueType = function.GivesNothing ? null : function.ResultType,
        };

    private static Completion Called(
        FunctionInModule declared,
        string written,
        CompletionSubject subject
    )
    {
        var function = declared.Function;
        var judgement = subject.Entities.Functions.Written.Judged(declared);

        // A body that is still being written has the type that it says, if it says one.
        var result = judgement.ResultType is { } found
            ? new DeclaredResult(found.Name, judgement.ResultCanBeNull)
            : function.DeclaredResult;

        var signature = SignatureOf(function.Name, function.Parameters);

        return new Completion(written, CompletionKind.Function)
        {
            Detail = result is null
                ? signature
                : $"{signature}: {TypeOf(result.DslType, result.CanBeNull)}",
            Documentation = subject.CommentOf(function.Location),
            Snippet = written + "($0)",
            ValueType = result?.DslType,
        };
    }

    private static string SignatureOf(DatabaseFunction function) =>
        function.GivesNothing
            ? SignatureOf(function.Name, function.Parameters)
            : $"{SignatureOf(function.Name, function.Parameters)}: {TypeOf(function.ResultType, function.ResultCanBeNull)}";

    private static string SignatureOf(string name, EquatableArray<FunctionParameter> parameters)
    {
        var declared = string.Join(
            ", ",
            parameters.Select(x => $"{x.Name}: {TypeOf(x.DslType, x.TakesNull)}")
        );

        return $"{name}({declared})";
    }

    private static string TypeOf(string name, bool canBeNull) => canBeNull ? name + "?" : name;
}
