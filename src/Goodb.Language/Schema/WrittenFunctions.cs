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

        Members = new ComputedMembers(inOrder);
        Functions = [.. inOrder.Where(x => x.Function.Extends is null)];
        _judged = new(Judge);
    }

    /// <summary>The functions that are called, in the order in which each was first declared.</summary>
    public IReadOnlyList<FunctionInModule> Functions { get; }

    /// <summary>The members that are read of a value (106), which are judged as the functions are.</summary>
    public ComputedMembers Members { get; }

    /// <summary>The computed members that the bodies read, each where it is named, for an editor.</summary>
    public IEnumerable<ReadMember> MembersRead =>
        _inOrder.SelectMany(x => _judged.Value[KeyOf(x)].Members);

    /// <summary>What is wrong with the bodies, in the order of the functions.</summary>
    public IEnumerable<DiagnosticInfo> Problems =>
        _inOrder.SelectMany(x => _judged.Value[KeyOf(x)].Problems);

    /// <summary>The types that the bodies are found to have, for an editor.</summary>
    public IEnumerable<DeclaredValue> Values =>
        _inOrder.SelectMany(x => _judged.Value[KeyOf(x)].Values);

    /// <summary>The function that the module writes by the name, if any.</summary>
    public FunctionInModule? Find(string module, string name) =>
        _declared.TryGetValue((module, name), out var found) ? found : null;

    /// <summary>
    /// The most that a computed member of the name writes its value, whatever type it is of; 1 where there is none.
    /// </summary>
    public int ReadsOfMember(string name) =>
        Members.Named(name).Select(x => Judged(x).WritesOfThis(canBeMissing: true)).Append(1).Max();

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

    // What a computed member is read of has a type that only judging the body finds, so a member that was not judged yet
    // is found while the body that reads it is: they are judged again in an order that knows it, until nothing is new.
    private Dictionary<(string Module, string Name), FunctionJudgement> Judge()
    {
        var members = new Dictionary<FunctionInModule, HashSet<FunctionInModule>>(
            FunctionCalls.ReferenceComparer.Instance
        );

        if (!Members.IsEmpty)
        {
            foreach (var function in _inOrder)
            {
                members[function] = new HashSet<FunctionInModule>(
                    MembersOfParameters(function),
                    FunctionCalls.ReferenceComparer.Instance
                );
            }
        }

        while (true)
        {
            var calls = new FunctionCalls(
                _inOrder,
                x => members.TryGetValue(x, out var read) ? CallsIn(x).Concat(read) : CallsIn(x)
            );

            var judged = Judge(calls);
            var isComplete = true;

            foreach (var (function, read) in members.Select(x => (x.Key, x.Value)))
            {
                foreach (var member in judged[KeyOf(function)].Members)
                {
                    if (read.Add(member.Member))
                    {
                        isComplete = false;
                    }
                }
            }

            if (isComplete)
            {
                return judged;
            }
        }
    }

    private IEnumerable<FunctionInModule> CallsIn(FunctionInModule function) =>
        FunctionCalls
            .ExpressionsOf(function)
            .OfType<FunctionExpression>()
            .Select(x => Called(x, function.Module))
            .OfType<FunctionInModule>();

    // 'this.member' and 'parameter.member', whose types are written.
    private IEnumerable<FunctionInModule> MembersOfParameters(FunctionInModule declared)
    {
        var parameters = declared.Function.Parameters;

        foreach (var property in FunctionCalls.ExpressionsOf(declared).OfType<PropertyExpression>())
        {
            if (
                property.Receiver.Unwrapped is ParameterExpression named
                && parameters.FirstOrDefault(x => x.Name == named.Name) is { } parameter
                && Members.Find(
                    GoodbType.From(parameter.DslType),
                    declared.Function.Extends?.Scalar,
                    property.Name
                )
                    is { } member
            )
            {
                yield return member;
            }
        }
    }

    private Dictionary<(string Module, string Name), FunctionJudgement> Judge(FunctionCalls calls)
    {
        var judged = new Dictionary<(string Module, string Name), FunctionJudgement>();
        var chains = new Dictionary<(string Module, string Name), int>();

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
                    Problem(DiagnosticDescriptors.FunctionCallsItself, function, function.Title, x)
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
                        function.Name,
                        $"it calls a function that calls another one, and so on, more than {LongestChain} deep"
                    )
                );
        }

        FunctionJudgement JudgedSoFar(FunctionInModule other) =>
            judged.TryGetValue(KeyOf(other), out var known) ? known : FunctionJudgement.Refused();

        var judgement = FunctionBodyJudge.Judge(declared, _project, JudgedSoFar);

        var members = judgement
            .Members.GroupBy(x => x.Location)
            .ToDictionary(x => x.Key, x => JudgedSoFar(x.First().Member));

        var reads = FunctionReads.Of(
            function,
            x =>
                Called(x, declared.Module) is { } other
                && judged.TryGetValue(KeyOf(other), out var known)
                    ? ReadsOf(other, known)
                    : null,
            // As of a value that may be missing, whether or not this one is.
            x =>
                members.TryGetValue(x, out var member) ? member.WritesOfThis(canBeMissing: true) : 1
        );

        return judgement with
        {
            Reads = reads,
        };
    }

    private static DiagnosticInfo Problem(
        DiagnosticDescriptor descriptor,
        WrittenFunction function,
        string named,
        string problem
    ) => new(descriptor, function.Location, new EquatableArray<string>([named, problem]));
}
