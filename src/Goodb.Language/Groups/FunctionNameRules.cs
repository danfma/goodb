using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// ORM371 for the names of functions that only the files of a project together show to be taken: by another function,
/// by a unit of the module, or by the standard library.
/// </summary>
internal static class FunctionNameRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<SchemaModel> schemas,
        IEnumerable<UnitDeclarations> units
    )
    {
        var unitNames = new HashSet<(string Module, string Name)>(
            // The generator holds no unit of a file with a syntax error, so a name is not taken by one.
            units
                .Where(file => !file.IsOfABrokenFile)
                .SelectMany(file => file.Units.Select(x => (file.ModuleName, x.Name)))
        );

        var declared = new HashSet<(string Module, string Name)>();

        // The second declaration of a name, in the order of the files, is the one reported.
        var functions = ProjectFunctions
            .InOrder(schemas)
            .SelectMany(x =>
                FunctionDeclaration.In(x).Select(f => (Module: x.ModuleName, Function: f))
            );

        foreach (var (module, function) in functions)
        {
            var isFirst = declared.Add((module, function.Name));

            var holder =
                module == LanguageFunctions.Library
                    ? $"the module '{module}' has the name of the library of the language"
                : !isFirst ? "another function of the module has it"
                : unitNames.Contains((module, function.Name)) ? "a unit of the module has it"
                : null;

            if (holder is not null)
            {
                yield return Taken(function, holder);
            }
        }
    }

    private static DiagnosticInfo Taken(FunctionDeclaration function, string holder) =>
        new(
            DiagnosticDescriptors.FunctionNameTaken,
            function.Location,
            new EquatableArray<string>([function.Name, "a function", holder])
        );
}
