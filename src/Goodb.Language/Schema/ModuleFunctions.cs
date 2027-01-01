using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Gives each file of a project the functions that its defaults and its indexes may call, whichever file declares them,
/// and judges those calls (066, 072, 101).
/// </summary>
internal static class ModuleFunctions
{
    private static readonly LocationInfo Nowhere = new(string.Empty, default, default);

    /// <summary>
    /// The files, each with the functions of its module, of two of one name the first declared, and with those of other
    /// modules that its defaults and its indexes call. What its indexes compute is known from here on
    /// (<see cref="ComputedIndexMembers.Resolved(IReadOnlyList{SchemaModel}, NamingConvention, TargetDatabase)"/>, 106): files
    /// that are only linked lack the indexes over computed members.
    /// </summary>
    /// <param name="files">The files of the project, linked.</param>
    /// <param name="convention">How the project names its columns, which the indexes over computed members read (106).</param>
    /// <param name="database">The databases of the project.</param>
    public static IReadOnlyList<SchemaModel> Shared(
        IEnumerable<SchemaModel> files,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        // An index may be over a member that the table keeps (116).
        var given = ComputedIndexMembers.Resolved(
            KeptMembers.Resolved([.. files], convention, database),
            convention,
            database
        );

        // The names alone are asked for here: no body is judged, so nothing is told of one.
        var project = new ProjectFunctions(given, TargetDatabase.Every, rows: null);

        return Called([
            .. given.Select(x =>
                ComputedMembersInRules.Told(x, given) with
                {
                    ModuleFunctions = Placeless(project, x.ModuleName),
                    WrittenFunctionsCalled = WrittenCalledBy(x, project),
                }
            ),
        ]);
    }

    /// <summary>
    /// Files or modules that have their <see cref="SchemaModel.ModuleFunctions"/> already, each given those of the
    /// others that its defaults and its indexes call (072, 101).
    /// </summary>
    public static IReadOnlyList<SchemaModel> Called(IReadOnlyList<SchemaModel> files)
    {
        var declared = files
            .SelectMany(x => x.ModuleFunctions.Select(f => (x.ModuleName, Function: f)))
            .ToLookup(x => (x.ModuleName, x.Function.Name), x => x.Function);

        return [.. files.Select(x => x with { FunctionsOfOtherModules = CalledBy(x, declared) })];
    }

    /// <summary>
    /// Whole modules that have their <see cref="SchemaModel.ModuleFunctions"/> alone, as those that the migrations give,
    /// each as the file that declares them: the queries of their views (099) find them there.
    /// </summary>
    public static IEnumerable<SchemaModel> DeclaredByModules(IEnumerable<SchemaModel> modules) =>
        modules.Select(x => x with { Functions = x.ModuleFunctions });

    private static EquatableArray<FunctionOfModule> CalledBy(
        SchemaModel file,
        ILookup<(string, string), DatabaseFunction> declared
    ) =>
        new([
            .. CallsOf(file)
                .Where(x => x.Library is { } module && module != file.ModuleName)
                .Select(x => (Module: x.Library!, x.Name))
                .Distinct()
                .SelectMany(x =>
                    declared[x].Take(1).Select(f => new FunctionOfModule(x.Module, f))
                ),
        ]);

    private static IEnumerable<FunctionExpression> CallsOf(SchemaModel file) =>
        file
            .Entities.SelectMany(x =>
                x.Properties.Select(y => y.Default?.Call)
                    .Concat(x.Properties.Concat(x.KeptMembers).SelectMany(CallsOfKept))
                    .Concat(x.Indexes.SelectMany(y => y.Members).SelectMany(y => y.Calls))
            )
            .OfType<FunctionExpression>();

    private static IEnumerable<FunctionExpression> CallsOfKept(PropertyModel member) =>
        member.Kept?.Calls ?? [];

    private static EquatableArray<string> WrittenCalledBy(
        SchemaModel file,
        ProjectFunctions project
    ) =>
        new([
            .. CallsOf(file)
                .Select(x => (Module: x.Library ?? file.ModuleName, x.Name))
                .Distinct()
                .Where(x => project.Written.Find(x.Module, x.Name) is not null)
                .Select(x => DeclaredFunctions.WrittenKey(x.Module, x.Name)),
        ]);

    // Without their places, which no rule of a default asks for: a line moved in the file that declares a function then
    // leaves the other files of the module equal to what they were.
    private static EquatableArray<DatabaseFunction> Placeless(
        ProjectFunctions project,
        string module
    ) => new([.. project.OfModule(module).Select(x => x with { Location = Nowhere })]);

    /// <summary>
    /// <c>ORM156</c> for each default of the file whose call the rules refuse, and <c>ORM508</c> for each index, told once
    /// for what is inherited.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        SchemaModel file,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var functions = DeclaredFunctions.Of(file);
        var targets = ReferenceTargets.Of(file.Reachable);

        return InheritedProblems.ToldOnce(
            file.Entities,
            x =>
                DefaultProblems(x, functions)
                    .Concat(IndexCallRules.Problems(x, functions, targets, convention, database))
        );
    }

    private static IEnumerable<DiagnosticInfo> DefaultProblems(
        EntityModel entity,
        DeclaredFunctions functions
    ) =>
        entity
            .Properties.Select(x => (Member: x, DefaultCall.Of(x, functions).Problem))
            .Where(x => x.Problem is not null)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.InvalidDefault,
                x.Member.NameLocation!,
                new EquatableArray<string>([entity.Name, x.Member.Name, x.Problem!])
            ));
}
