using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Groups;

/// <summary>A unit and the file that declares it.</summary>
internal sealed record PlacedUnit(UnitDeclaration Unit, string FilePath);

/// <summary>
/// What the files of one namespace (one folder and module) declare together: a group may be split over them, and
/// their names meet in the same C# scope.
/// </summary>
/// <param name="Namespace">The generated namespace.</param>
/// <param name="Units">
/// The units: those of whole files in file order, then those of broken ones, so that a rule that reports at the first of
/// several reports where a build, which counts no broken file, does.
/// </param>
/// <param name="Entities">The entity types in the namespace, each with where it is named.</param>
/// <param name="Records">The record types in the namespace, one for each declaration.</param>
/// <param name="SessionRecords">The records of the values of the session, one for each module.</param>
internal sealed record NamespaceUnits(
    string Namespace,
    IReadOnlyList<PlacedUnit> Units,
    IReadOnlyDictionary<string, LocationInfo> Entities,
    IReadOnlyList<(string Name, LocationInfo Location)> Records,
    IReadOnlyList<SessionRecord> SessionRecords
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

    /// <summary>
    /// Whether the property of the group would have the name of the class that declares it, so that there is none.
    /// </summary>
    public bool IsNamedAsItsClass(GroupName group) => group.PropertyName == DeclaringClass;

    /// <summary>What is wrong with the names that meet in the namespace.</summary>
    public IEnumerable<DiagnosticInfo> Problems() =>
        UnitNameRules.Check(this).Concat(NamespaceTypeRules.Check(this));

    public static IEnumerable<NamespaceUnits> Of(
        IEnumerable<UnitDeclarations> files,
        IEnumerable<DeclaredEntities> declaredEntities,
        ProjectSettings settings
    )
    {
        var entities = declaredEntities
            .SelectMany(
                x => x.Entities,
                (file, entity) =>
                    (
                        Namespace: settings.NamespaceOf(file.FilePath, file.ModuleName),
                        entity.Name,
                        file.FilePath,
                        Location: entity.Location
                            ?? new LocationInfo(file.FilePath, default, default)
                    )
            )
            .ToLookup(x => x.Namespace, System.StringComparer.Ordinal);

        var records = declaredEntities
            .SelectMany(
                x => x.Records,
                (file, item) =>
                    (
                        Namespace: settings.NamespaceOf(file.FilePath, file.ModuleName),
                        item.Name,
                        file.FilePath,
                        Location: item.Location ?? new LocationInfo(file.FilePath, default, default)
                    )
            )
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .ToLookup(x => x.Namespace, System.StringComparer.Ordinal);

        var sessionRecords = declaredEntities
            .Select(x => x.SessionRecord)
            .OfType<SessionRecord>()
            .Distinct()
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .ToLookup(x => x.NamespaceIn(settings), System.StringComparer.Ordinal);

        return files
            .OrderBy(x => x.IsOfABrokenFile)
            .ThenBy(x => x.FilePath, System.StringComparer.Ordinal)
            .GroupBy(
                x => settings.NamespaceOf(x.FilePath, x.ModuleName),
                System.StringComparer.Ordinal
            )
            .Select(x => new NamespaceUnits(
                x.Key,
                [
                    .. x.SelectMany(
                        f => f.Units,
                        (file, unit) => new PlacedUnit(unit, file.FilePath)
                    ),
                ],
                // One declared twice is ORM013, and two modules that give one namespace an entity each are ORM131.
                entities[x.Key]
                    .GroupBy(e => e.Name, System.StringComparer.Ordinal)
                    .ToDictionary(
                        e => e.Key,
                        e =>
                            e.OrderBy(d => d.FilePath, System.StringComparer.Ordinal)
                                .First()
                                .Location,
                        System.StringComparer.Ordinal
                    ),
                [.. records[x.Key].Select(s => (s.Name, s.Location))],
                [.. sessionRecords[x.Key]]
            ));
    }
}
