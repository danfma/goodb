using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A function that is written in GoodbQL, with the module that declares it.</summary>
internal sealed record FunctionInModule(string Module, WrittenFunction Function);

/// <summary>
/// The functions that the modules of a project write in GoodbQL (103), each judged once, after those that it calls.
/// </summary>
internal sealed class WrittenFunctions
{
    // A call in a call goes as deep in the compiler as in the text that it becomes.
    private const int LongestChain = 32;

    private readonly Dictionary<(string Module, string Name), FunctionInModule> _declared = new();
    private readonly List<FunctionInModule> _inOrder;
    private readonly ProjectFunctions _project;

    private readonly System.Lazy<
        Dictionary<(string Module, string Name), FunctionJudgement>
    > _judged;

    /// <param name="inOrder">The functions, in the order in which each was first declared.</param>
    /// <param name="project">All that a body may call.</param>
    public WrittenFunctions(IReadOnlyList<FunctionInModule> inOrder, ProjectFunctions project)
    {
        _inOrder = [.. inOrder];
        _project = project;

        foreach (var declared in inOrder)
        {
            _declared[KeyOf(declared)] = declared;
        }

        _judged = new(Judge);
    }

    /// <summary>The functions, in the order in which each was first declared.</summary>
    public IReadOnlyList<FunctionInModule> InOrder => _inOrder;

    /// <summary>What is wrong with the bodies, in the order of the functions.</summary>
    public IEnumerable<DiagnosticInfo> Problems =>
        _inOrder.SelectMany(x => _judged.Value[KeyOf(x)].Problems);

    /// <summary>The types that the bodies are found to have, for an editor.</summary>
    public IEnumerable<DeclaredValue> Values =>
        _inOrder.SelectMany(x => _judged.Value[KeyOf(x)].Values);

    /// <summary>The function that the module writes by the name, if any.</summary>
    public FunctionInModule? Find(string module, string name) =>
        _declared.TryGetValue((module, name), out var found) ? found : null;

    public FunctionJudgement Judged(FunctionInModule function) => _judged.Value[KeyOf(function)];

    /// <summary>
    /// How often a call that <paramref name="module"/> writes reads each of its arguments, or null where the call is of
    /// no function that is written here.
    /// </summary>
    public IReadOnlyList<int>? ReadsOf(FunctionExpression call, string module) =>
        Called(call, module) is { } called ? ReadsOf(called, Judged(called)) : null;

    private static IReadOnlyList<int> ReadsOf(
        FunctionInModule called,
        FunctionJudgement judgement
    ) => [.. called.Function.Parameters.Select(x => judgement.ReadsOf(x.Name))];

    private static (string Module, string Name) KeyOf(FunctionInModule function) =>
        (function.Module, function.Function.Name);

    private FunctionInModule? Called(FunctionExpression call, string module) =>
        call.IsOfTheDatabase ? Find(call.Library ?? module, call.Name) : null;

    private Dictionary<(string Module, string Name), FunctionJudgement> Judge()
    {
        var judged = new Dictionary<(string Module, string Name), FunctionJudgement>();
        var chains = new Dictionary<(string Module, string Name), int>();
        var calls = new FunctionCalls(_inOrder, Called);

        foreach (var function in calls.CalledFirst)
        {
            var key = KeyOf(function);

            // Those of a circle are judged before one another, and are told as one.
            var called = calls.Of(function).Where(x => judged.ContainsKey(KeyOf(x))).ToList();

            chains[key] = 1 + called.Select(x => chains[KeyOf(x)]).DefaultIfEmpty(0).Max();

            judged[key] = Judge(function, calls, called, chains[key], judged);
        }

        return judged;
    }

    private FunctionJudgement Judge(
        FunctionInModule declared,
        FunctionCalls calls,
        IReadOnlyList<FunctionInModule> called,
        int chain,
        Dictionary<(string Module, string Name), FunctionJudgement> judged
    )
    {
        var function = declared.Function;

        if (calls.CirclesToldAt(declared) is { Count: > 0 } circles)
        {
            return FunctionJudgement.Refused([
                .. circles.Select(x =>
                    Problem(DiagnosticDescriptors.FunctionCallsItself, function, x)
                ),
            ]);
        }

        if (function.IsBroken || function.Result is null || calls.IsInACircle(declared))
        {
            return FunctionJudgement.Refused();
        }

        if (chain > LongestChain)
        {
            // Told once, at the first that goes too far.
            return called.Any(x => judged[KeyOf(x)].IsBroken)
                ? FunctionJudgement.Refused()
                : FunctionJudgement.Refused(
                    Problem(
                        DiagnosticDescriptors.FunctionCallTooLarge,
                        function,
                        $"it calls a function that calls another one, and so on, more than {LongestChain} deep"
                    )
                );
        }

        var reads = FunctionReads.Of(
            function,
            x =>
                Called(x, declared.Module) is { } other
                && judged.TryGetValue(KeyOf(other), out var known)
                    ? ReadsOf(other, known)
                    : null
        );

        return FunctionBodyJudge.Judge(
            declared,
            reads,
            _project,
            x => judged.TryGetValue(KeyOf(x), out var known) ? known : FunctionJudgement.Refused()
        );
    }

    private static DiagnosticInfo Problem(
        DiagnosticDescriptor descriptor,
        WrittenFunction function,
        string problem
    ) => new(descriptor, function.Location, new EquatableArray<string>([function.Name, problem]));
}
