using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Gives each file of a project the functions that its defaults may call, whichever file declares them, and judges
/// those defaults (066, 072).
/// </summary>
internal static class ModuleFunctions
{
    private static readonly LocationInfo Nowhere = new(string.Empty, default, default);

    /// <summary>
    /// The files, each with the functions of its module, of two of one name the first declared, and with those of other
    /// modules that its defaults call.
    /// </summary>
    public static IReadOnlyList<SchemaModel> Shared(IEnumerable<SchemaModel> files)
    {
        var given = files.ToList();
        var project = new ProjectFunctions(given);

        return Called([
            .. given.Select(x => x with { ModuleFunctions = Placeless(project, x.ModuleName) }),
        ]);
    }

    /// <summary>
    /// Files or modules that have their <see cref="SchemaModel.ModuleFunctions"/> already, each given those of the
    /// others that its defaults call (072).
    /// </summary>
    public static IReadOnlyList<SchemaModel> Called(IReadOnlyList<SchemaModel> files)
    {
        var declared = files
            .SelectMany(x => x.ModuleFunctions.Select(f => (x.ModuleName, Function: f)))
            .ToLookup(x => (x.ModuleName, x.Function.Name), x => x.Function);

        return [.. files.Select(x => x with { FunctionsOfOtherModules = CalledBy(x, declared) })];
    }

    private static EquatableArray<FunctionOfModule> CalledBy(
        SchemaModel file,
        ILookup<(string, string), DatabaseFunction> declared
    ) =>
        new([
            .. file
                .Entities.SelectMany(x => x.Properties)
                .Select(x => x.Default?.Call)
                .Where(x => x?.Library is { } module && module != file.ModuleName)
                .Select(x => (Module: x!.Library!, x.Name))
                .Distinct()
                .SelectMany(x =>
                    declared[x].Take(1).Select(f => new FunctionOfModule(x.Module, f))
                ),
        ]);

    // Without their places, which no rule of a default asks for: a line moved in the file that declares a function then
    // leaves the other files of the module equal to what they were.
    private static EquatableArray<DatabaseFunction> Placeless(
        ProjectFunctions project,
        string module
    ) => new([.. project.OfModule(module).Select(x => x with { Location = Nowhere })]);

    /// <summary><c>ORM156</c> for each default of the file whose call the rules refuse, told once for what is inherited.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(SchemaModel file) =>
        InheritedProblems.ToldOnce(
            file.Entities,
            entity =>
                entity
                    .Properties.Select(x =>
                        (Member: x, DefaultCall.Of(x, DeclaredFunctions.Of(file)).Problem)
                    )
                    .Where(x => x.Problem is not null)
                    .Select(x => new DiagnosticInfo(
                        DiagnosticDescriptors.InvalidDefault,
                        x.Member.NameLocation!,
                        new EquatableArray<string>([entity.Name, x.Member.Name, x.Problem!])
                    ))
        );
}
