using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Groups;

/// <summary>A unit and the file that declares it.</summary>
internal sealed record PlacedUnit(UnitDeclaration Unit, string FilePath);

/// <summary>
/// What the files of one namespace (one folder and module) declare together: a group may be split over them, and
/// their names meet in the same C# scope.
/// </summary>
/// <param name="Namespace">The generated namespace.</param>
/// <param name="Units">The units, in file order.</param>
/// <param name="Entities">The names of the entity types in the namespace.</param>
internal sealed record NamespaceUnits(
    string Namespace,
    IReadOnlyList<PlacedUnit> Units,
    ISet<string> Entities
)
{
    /// <summary>The class that declares the properties of the session: <c>{Module}Groups</c>.</summary>
    public string DeclaringClass => Module + "Groups";

    private string Module => Namespace.Substring(Namespace.LastIndexOf('.') + 1);

    /// <summary>The class that holds a unit outside any group: <c>{Module}Queries</c> or <c>{Module}Commands</c>.</summary>
    public string ClassOf(UnitDeclaration unit) =>
        Module + (unit.IsMutation ? "Commands" : "Queries");

    /// <summary>The groups, in ordinal order, each with its units from every file.</summary>
    public IEnumerable<IGrouping<string, PlacedUnit>> Groups =>
        Units
            .Where(x => x.Unit.Group is not null)
            .GroupBy(x => x.Unit.Group!.Value.PropertyName, System.StringComparer.Ordinal)
            .OrderBy(x => x.Key, System.StringComparer.Ordinal);

    public static IEnumerable<NamespaceUnits> Of(
        IEnumerable<UnitDeclarations> files,
        IEnumerable<DeclaredEntities> declaredEntities,
        GeneratorConfig config
    )
    {
        string NamespaceOf(string filePath, string moduleName) =>
            Naming.ComputeNamespace(config.RootNamespace, config.ProjectDir, filePath, moduleName);

        var entities = declaredEntities
            .SelectMany(
                x => x.Names,
                (file, name) => (Namespace: NamespaceOf(file.FilePath, file.ModuleName), name)
            )
            .ToLookup(x => x.Namespace, x => x.name, System.StringComparer.Ordinal);

        return files
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => NamespaceOf(x.FilePath, x.ModuleName), System.StringComparer.Ordinal)
            .Select(x => new NamespaceUnits(
                x.Key,
                [
                    .. x.SelectMany(
                        f => f.Units,
                        (file, unit) => new PlacedUnit(unit, file.FilePath)
                    ),
                ],
                new HashSet<string>(entities[x.Key], System.StringComparer.Ordinal)
            ));
    }
}
