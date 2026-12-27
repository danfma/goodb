using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Gives each file of a project the functions of its module, whichever file declares them, and judges the defaults that
/// call them (066).
/// </summary>
internal static class ModuleFunctions
{
    private static readonly LocationInfo Nowhere = new(string.Empty, default, default);

    /// <summary>The files, each with the functions of its module; of two of one name, the first declared.</summary>
    public static IReadOnlyList<SchemaModel> Shared(IEnumerable<SchemaModel> files)
    {
        var given = files.ToList();
        var project = new ProjectFunctions(given);

        return
        [
            .. given.Select(x => x with { ModuleFunctions = Placeless(project, x.ModuleName) }),
        ];
    }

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
                        (
                            Member: x,
                            DefaultCall.Of(x, file.ModuleName, file.ModuleFunctions).Problem
                        )
                    )
                    .Where(x => x.Problem is not null)
                    .Select(x => new DiagnosticInfo(
                        DiagnosticDescriptors.InvalidDefault,
                        x.Member.NameLocation!,
                        new EquatableArray<string>([entity.Name, x.Member.Name, x.Problem!])
                    ))
        );
}
