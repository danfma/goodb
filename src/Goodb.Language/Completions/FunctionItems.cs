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
        module == NativeFunction.Now.Library
            ?
            [
                new Completion(NativeFunction.Now.Name, CompletionKind.Function)
                {
                    Written = NativeFunction.Now.Name + "()",
                    ValueType = GoodbType.DateTime,
                },
            ]
            : subject
                .Entities.Functions.OfModule(module)
                .Select(x => new Completion(x.Name, CompletionKind.Function)
                {
                    Detail = SignatureOf(x),
                    Documentation = subject.CommentOf(x.Location),
                    Snippet = x.Name + "($0)",
                    ValueType = x.ResultType,
                });

    // What another module declares is called with its name before it.
    public static IEnumerable<Completion> QualifiedFunctions(CompletionSubject subject) =>
        subject
            .Entities.Functions.OutsideOf(subject.Module)
            .Select(x => new Completion(x.Module + "." + x.Function.Name, CompletionKind.Function)
            {
                Detail = SignatureOf(x.Function),
                Documentation = subject.CommentOf(x.Function.Location),
                Snippet = x.Module + "." + x.Function.Name + "($0)",
                ValueType = x.Function.ResultType,
            });

    // The function of the library of the language, which a value may call wherever it stands in a unit.
    public static Completion LibraryCall() =>
        new(NativeFunction.Now.Library + "::" + NativeFunction.Now.Name, CompletionKind.Function)
        {
            Written = NativeFunction.Now.Call,
            ValueType = GoodbType.DateTime,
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
