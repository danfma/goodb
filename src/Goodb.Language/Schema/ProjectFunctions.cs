using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The functions that the modules of a project declare: those of the database (042), and those written in GoodbQL (103).
/// </summary>
internal sealed class ProjectFunctions
{
    private readonly Dictionary<(string Module, string Name), DatabaseFunction> _declared = new();

    // A dictionary promises no order, and what is made of 'OfModule' is compared by its order.
    private readonly List<(string Module, DatabaseFunction Function)> _inOrder = new();

    /// <param name="schemas">The files that declare them.</param>
    /// <param name="database">The databases of the project, which decide what is told of the bodies.</param>
    /// <param name="rows">The entities whose rows have computed members (106), or null where nobody reads one.</param>
    public ProjectFunctions(
        IEnumerable<SchemaModel> schemas,
        TargetDatabase database,
        ProjectEntities? rows
    )
    {
        Database = database;

        var names = new HashSet<(string Module, string Name)>();
        var written = new List<FunctionInModule>();

        // The second declaration of a name is reported (ORM371) and reaches no call.
        foreach (var schema in InOrder(schemas))
        {
            foreach (var function in FunctionDeclaration.In(schema))
            {
                var key = (schema.ModuleName, function.Name);

                if (!names.Add(key))
                {
                    continue;
                }

                if (function.OfTheDatabase is { } ofTheDatabase)
                {
                    _declared[key] = ofTheDatabase;
                    _inOrder.Add((schema.ModuleName, ofTheDatabase));
                }
                else
                {
                    written.Add(new FunctionInModule(schema.ModuleName, function.Written!));
                }
            }
        }

        // A member that is declared twice is reported as well, and the first is read. Which entity a name means depends on
        // the module that writes it.
        var members = new HashSet<(string? Module, string Type, string Member)>();

        foreach (var schema in InOrder(schemas))
        {
            written.AddRange(
                schema
                    .TypeExtensions.SelectMany(x => x.Members)
                    .Where(x =>
                        members.Add(
                            (x.IsOfRows ? schema.ModuleName : null, x.Extends!.Name, x.MemberName)
                        )
                    )
                    .Select(x => new FunctionInModule(schema.ModuleName, x))
            );
        }

        Written = new WrittenFunctions(written, this, rows);
    }

    /// <summary>The databases that the project says its schema runs on (077).</summary>
    public TargetDatabase Database { get; }

    /// <summary>Those that are written in GoodbQL, which the database knows nothing of (103).</summary>
    public WrittenFunctions Written { get; }

    /// <summary>The files in the order by which a declaration of a name is the first one.</summary>
    public static IEnumerable<SchemaModel> InOrder(IEnumerable<SchemaModel> schemas) =>
        schemas.OrderBy(x => x.FilePath, System.StringComparer.Ordinal);

    /// <summary>The functions that the other modules declare, each with its module.</summary>
    public IEnumerable<(string Module, DatabaseFunction Function)> OutsideOf(string module) =>
        _declared.Where(x => x.Key.Module != module).Select(x => (x.Key.Module, x.Value));

    /// <summary>The functions that the module declares, in the order in which each was first declared.</summary>
    public IEnumerable<DatabaseFunction> OfModule(string module) =>
        _inOrder.Where(x => x.Module == module).Select(x => x.Function);

    /// <summary>The type of what a call in a module gives, or null where it means no function that has one.</summary>
    /// <param name="call">The call.</param>
    /// <param name="module">The module that writes it.</param>
    /// <param name="judged">What a function that is written in GoodbQL is found to be; null for what the project says.</param>
    public GoodbType? ResultTypeOf(
        FunctionExpression call,
        string module,
        System.Func<FunctionInModule, FunctionJudgement>? judged = null
    )
    {
        if (!call.IsOfTheDatabase)
        {
            return null;
        }

        if (Find(call.Library ?? module, call.Name) is { } function)
        {
            // One that is still being written has no type yet.
            return string.IsNullOrWhiteSpace(function.ResultType)
                ? null
                : GoodbType.From(function.ResultType);
        }

        return
            Written.Find(call.Library ?? module, call.Name) is { } written
            && (judged ?? Written.Judged)(written) is { IsBroken: false } found
            ? found.ResultType
            : null;
    }

    /// <summary>
    /// The functions of the database without <c>@pure</c> that a call in a module runs: itself, or those that the body of
    /// what it calls does (107, 111).
    /// </summary>
    public IEnumerable<string> ImpureFunctionsOf(FunctionExpression call, string module)
    {
        if (!IsCall(call, module))
        {
            return [];
        }

        return Written.Find(DeclaredIn(call, module), call.Name) is { } written
                ? ImpureFunctionsOf([written])
            : IsPure(call, module) ? []
            : [call.Name];
    }

    /// <summary>
    /// The functions of the database without <c>@pure</c> that the bodies run: themselves, or through the functions that
    /// they call and the computed members that they read (106).
    /// </summary>
    public IEnumerable<string> ImpureFunctionsOf(IEnumerable<FunctionInModule> bodies)
    {
        var seen = new HashSet<FunctionInModule>(FunctionCalls.ReferenceComparer.Instance);
        var left = new Stack<FunctionInModule>(bodies);

        while (left.Count > 0)
        {
            var body = left.Pop();

            if (!seen.Add(body))
            {
                continue;
            }

            foreach (var call in FunctionCalls.In(body).Where(x => IsCall(x, body.Module)))
            {
                if (Written.Find(DeclaredIn(call, body.Module), call.Name) is { } called)
                {
                    left.Push(called);
                }
                else if (!IsPure(call, body.Module))
                {
                    yield return call.Name;
                }
            }

            foreach (var read in Written.Judged(body).Members)
            {
                left.Push(read.Member);
            }
        }
    }

    private bool IsPure(FunctionExpression call, string module) =>
        Find(DeclaredIn(call, module), call.Name) is { IsPure: true };

    private static string DeclaredIn(FunctionExpression call, string module) =>
        call.IsOfTheDatabase ? call.Library ?? module : module;

    // A name of the language that the module declares too is its call, where it stands alone (105).
    private bool IsCall(FunctionExpression call, string module) =>
        call.IsOfTheDatabase
        || (
            call.IsNamedAlone
            && (Find(module, call.Name) is not null || Written.Find(module, call.Name) is not null)
        );

    /// <summary>The function of the database that the module declares by the name, if any.</summary>
    public DatabaseFunction? Find(string module, string name) =>
        _declared.TryGetValue((module, name), out var function) ? function : null;

    /// <summary>The module that declares the function of the database.</summary>
    public string ModuleOf(DatabaseFunction function) =>
        _inOrder.First(x => ReferenceEquals(x.Function, function)).Module;

    /// <summary>The modules that declare a function of the name, in order.</summary>
    public IReadOnlyList<string> ModulesDeclaring(string name) =>
        [
            .. _declared
                .Keys.Concat(Written.Functions.Select(x => (x.Module, x.Function.Name)))
                .Where(x => x.Name == name)
                .Select(x => x.Module)
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ];
}
