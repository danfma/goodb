using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Types;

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

    // Those that read a value, or nothing: what a row has is known only once the views are read.
    private readonly List<FunctionInModule> _ofValues;
    private readonly ProjectFunctions _project;
    private readonly ProjectEntities? _rows;

    private readonly System.Lazy<
        Dictionary<(string Module, string Name), FunctionJudgement>
    > _judged;

    private readonly object _judgingOfRows = new();

    // Replaced when a view that had no members has them.
    private Dictionary<(string Module, string Name), FunctionJudgement> _judgedOfRows = new();

    /// <param name="inOrder">The functions, in the order in which each was first declared.</param>
    /// <param name="project">All that a body may call.</param>
    /// <param name="rows">The entities whose rows have computed members, or null where nobody reads one.</param>
    public WrittenFunctions(
        IReadOnlyList<FunctionInModule> inOrder,
        ProjectFunctions project,
        ProjectEntities? rows
    )
    {
        _ofValues = [.. inOrder.Where(x => !x.Function.IsOfRows)];
        _project = project;
        _rows = rows;

        foreach (var declared in _ofValues)
        {
            _declared[KeyOf(declared)] = declared;
        }

        Members = new ComputedMembers(_ofValues);
        RowMembers = new RowMembers([.. inOrder.Where(x => x.Function.IsOfRows)], rows);
        Functions = [.. inOrder.Where(x => x.Function.Extends is null)];
        _judged = new(() => Judge(_ofValues));
    }

    /// <summary>The functions that are called, in the order in which each was first declared.</summary>
    public IReadOnlyList<FunctionInModule> Functions { get; }

    /// <summary>The members that are read of a value (106), which are judged as the functions are.</summary>
    public ComputedMembers Members { get; }

    /// <summary>The members that are read of a row (106), which are judged as the functions are.</summary>
    public RowMembers RowMembers { get; }

    /// <summary>The computed members that the bodies read, each where it is named, for an editor.</summary>
    public IEnumerable<ReadMember> MembersRead => All.SelectMany(x => Judged(x).Members);

    /// <summary>What is wrong with the bodies, in the order of the functions.</summary>
    public IEnumerable<DiagnosticInfo> Problems => All.SelectMany(x => Judged(x).Problems);

    /// <summary>The types that the bodies are found to have, for an editor.</summary>
    public IEnumerable<DeclaredValue> Values => All.SelectMany(x => Judged(x).Values);

    private IEnumerable<FunctionInModule> All => _ofValues.Concat(RowMembers.Declared);

    /// <summary>Whether a value of some type, or a row of some entity, has a computed member of the name.</summary>
    public bool HasMemberNamed(string name) =>
        Members.HasOneNamed(name) || RowMembers.HasOneNamed(name);

    /// <summary>The computed members of the name, of whatever type or entity.</summary>
    public IEnumerable<FunctionInModule> MembersNamed(string name) =>
        Members.Named(name).Concat(RowMembers.Named(name));

    /// <summary>The function that the module writes by the name, if any.</summary>
    public FunctionInModule? Find(string module, string name) =>
        _declared.TryGetValue((module, name), out var found) ? found : null;

    /// <summary>
    /// The most that a computed member of the name writes its value, whatever type it is of; 1 where there is none. A row is no
    /// value: each of its columns is the same however often it is read.
    /// </summary>
    public int ReadsOfMember(string name) =>
        Members.Named(name).Select(x => Judged(x).WritesOfThis(canBeMissing: true)).Append(1).Max();

    public FunctionJudgement Judged(FunctionInModule function) =>
        function.Function.IsOfRows ? JudgedOfRow(function) : _judged.Value[KeyOf(function)];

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

    // Those of every entity together, since they read one another through the references. The entities are asked for when
    // the first of them is read, which is after the query of a view that has any.
    private FunctionJudgement JudgedOfRow(FunctionInModule member)
    {
        lock (_judgingOfRows)
        {
            if (_judgedOfRows.TryGetValue(KeyOf(member), out var known))
            {
                return known;
            }

            if (RowMembers.OwnerOf(member) is not { } owner)
            {
                return FunctionJudgement.Refused([.. ProblemsOfType(member)]);
            }

            // What it lacks is told where it is declared. A view has its members later, and is asked again then.
            if (owner.Model.LacksMembers)
            {
                return FunctionJudgement.Refused();
            }

            _judgedOfRows = Judge([
                .. RowMembers.Declared.Where(x =>
                    RowMembers.OwnerOf(x) is { Model.LacksMembers: false }
                ),
            ]);

            return _judgedOfRows[KeyOf(member)];
        }
    }

    // At the first member alone, since it is the extension that names the type.
    private IEnumerable<DiagnosticInfo> ProblemsOfType(FunctionInModule member)
    {
        var type = member.Function.Extends!;

        var first = RowMembers.Declared.First(x => x.Function.Extends!.Location == type.Location);

        if (_rows is null || !ReferenceEquals(first, member))
        {
            yield break;
        }

        var modules = _rows
            .DeclarationsNamed(QualifiedTypeName.Parse(type.Name).Name)
            .Select(x => x.Module)
            .ToList();

        // One that no module has was refused where it is declared.
        if (modules.Count > 1)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidFunctionDeclaration,
                type.Location,
                new EquatableArray<string>([
                    $"Extension of '{type.Name}'",
                    $"the modules {string.Join(", ", modules)} each declare one; write the module in front of it, as in '{modules[0]}.{type.Name}'",
                ])
            );
        }
    }

    private static (string Module, string Name) KeyOf(FunctionInModule function) =>
        (function.Module, function.Function.Name);

    private FunctionInModule? Called(FunctionExpression call, string module) =>
        call.IsOfTheDatabase ? Find(call.Library ?? module, call.Name) : null;

    // What a computed member is read of has a type that only judging the body finds, so a member that was not judged yet
    // is found while the body that reads it is: they are judged again in an order that knows it, until nothing is new.
    private Dictionary<(string Module, string Name), FunctionJudgement> Judge(
        IReadOnlyList<FunctionInModule> functions
    )
    {
        var members = new Dictionary<FunctionInModule, HashSet<FunctionInModule>>(
            FunctionCalls.ReferenceComparer.Instance
        );

        if (!Members.IsEmpty || functions.Any(x => x.Function.IsOfRows))
        {
            foreach (var function in functions)
            {
                members[function] = new HashSet<FunctionInModule>(
                    MembersOfParameters(function).Concat(MembersOfThisRow(function)),
                    FunctionCalls.ReferenceComparer.Instance
                );
            }
        }

        // A value that a row reads is of the other group, which reads no row and is judged when it is asked for.
        var group = new HashSet<FunctionInModule>(
            functions,
            FunctionCalls.ReferenceComparer.Instance
        );

        while (true)
        {
            var calls = new FunctionCalls(
                functions,
                x =>
                    (
                        members.TryGetValue(x, out var read) ? CallsIn(x).Concat(read) : CallsIn(x)
                    ).Where(group.Contains)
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

    // 'this.member' of a row, which may come by what the entity extends.
    private IEnumerable<FunctionInModule> MembersOfThisRow(FunctionInModule declared)
    {
        if (!declared.Function.IsOfRows)
        {
            return [];
        }

        var row = RowMembers.OwnerOf(declared)!.SeenFrom(unitNamespace: string.Empty);

        return FunctionCalls
            .ExpressionsOf(declared)
            .OfType<NameExpression>()
            .Where(x => x.Segments.Count > 1 && x.Segments[0].Text == WrittenFunction.This)
            .Select(x => RowMembers.Find(row, x.Segments[1].Text))
            .OfType<FunctionInModule>();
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

        // One of the group that is not judged yet is read for now alone: the group is judged again in an order that knows it.
        FunctionJudgement JudgedSoFar(FunctionInModule other) =>
            judged.TryGetValue(KeyOf(other), out var known) ? known
            : calls.Has(other) ? FunctionJudgement.Refused()
            : Judged(other);

        var judgement = FunctionBodyJudge.Judge(declared, _project, _rows, JudgedSoFar);

        var members = judgement
            .Members.GroupBy(x => x.Location)
            .ToDictionary(x => x.Key, x => JudgedSoFar(x.First().Member));

        var reads = FunctionReads.Of(
            function,
            x =>
                Called(x, declared.Module) is { } other
                && (function.IsOfRows || judged.ContainsKey(KeyOf(other)))
                    ? ReadsOf(other, JudgedSoFar(other))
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
