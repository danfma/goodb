using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// The list of the types the generator writes in one namespace, and ORM131 for two of one name. An entity whose name
/// a group needs is ORM054, which <see cref="UnitNameRules"/> reports.
/// </summary>
internal static class NamespaceTypeRules
{
    public static IEnumerable<DiagnosticInfo> Check(NamespaceUnits scope) =>
        Types(scope)
            .GroupBy(x => x.Name, System.StringComparer.Ordinal)
            .SelectMany(x =>
            {
                var first = x.First();

                return x.Skip(1)
                    .Where(other =>
                        first.Origin != TypeOrigin.Entity || other.Origin != TypeOrigin.Group
                    )
                    .Select(other => new DiagnosticInfo(
                        DiagnosticDescriptors.RepeatedTypeName,
                        other.Location,
                        new EquatableArray<string>([x.Key, first.Description, other.Description])
                    ));
            });

    /// <summary>
    /// What gives way where two types have one name. What somebody declared by that very name does, so that all that is
    /// generated for the others stays; of two that were declared, or of two that were not, the later one does.
    /// </summary>
    public static IEnumerable<NamespaceType> Refused(NamespaceUnits scope) =>
        Types(scope)
            .GroupBy(x => x.Name, System.StringComparer.Ordinal)
            .SelectMany(x =>
            {
                var holder = x.FirstOrDefault(type => type.Declared is null) ?? x.First();

                return x.Where(type => !ReferenceEquals(type, holder));
            });

    // What the build takes from the schema first, so that a clash is reported at the unit where there is one.
    private static IEnumerable<NamespaceType> Types(NamespaceUnits scope)
    {
        var entities = scope.Entities.OrderBy(x => x.Key, System.StringComparer.Ordinal).ToList();

        // First, as nobody writes its name: a clash is reported at the other, which can be renamed.
        return scope
            .SessionRecords.Select(x => new NamespaceType(
                x.Name,
                $"the record of the session values of the module '{x.Module}'",
                InFile(x.FilePath),
                TypeOrigin.Other
            ))
            .Concat(
                entities.Select(x => new NamespaceType(
                    x.Key,
                    $"the entity '{x.Key}'",
                    x.Value,
                    TypeOrigin.Entity
                )
                {
                    Declared = new WithheldType(DeclaredTypeKind.Entity, x.Value.FilePath, x.Key),
                })
            )
            .Concat(
                entities.Select(x => new NamespaceType(
                    x.Key + "Binding",
                    $"the binding of the entity '{x.Key}'",
                    x.Value,
                    TypeOrigin.Other
                ))
            )
            .Concat(
                scope.Records.Select(x => new NamespaceType(
                    x.Name,
                    $"the record '{x.Name}'",
                    x.Location,
                    TypeOrigin.Other
                )
                {
                    Declared = new WithheldType(
                        DeclaredTypeKind.Record,
                        x.Location.FilePath,
                        x.Name
                    ),
                })
            )
            .Concat(UnitClasses(scope))
            .Concat(GroupTypes(scope))
            .Concat(DeclaringClass(scope))
            .Concat(Records(scope));
    }

    private static IEnumerable<NamespaceType> UnitClasses(NamespaceUnits scope) =>
        scope
            .Units.Where(x => x.Unit.Group is null)
            .GroupBy(x => scope.ClassOf(x.Unit), System.StringComparer.Ordinal)
            .Select(x => new NamespaceType(
                x.Key,
                "the class of the "
                    + (x.First().Unit.IsMutation ? "mutations" : "queries")
                    + " of the module",
                LocationOf(x.First()),
                TypeOrigin.Other
            ));

    private static IEnumerable<NamespaceType> GroupTypes(NamespaceUnits scope) =>
        scope.Groups.Select(x =>
        {
            var group = x.First().Unit.Group!.Value;

            return new NamespaceType(
                group.TypeName,
                $"the group '{group.Authored}'",
                LocationOf(x.First()),
                TypeOrigin.Group
            );
        });

    // An entity of its name is told at each group (ORM054).
    private static IEnumerable<NamespaceType> DeclaringClass(NamespaceUnits scope) =>
        scope
            .Groups.Take(1)
            .Select(x => new NamespaceType(
                scope.DeclaringClass,
                "the class of the groups of the module",
                LocationOf(x.First()),
                TypeOrigin.Group
            ));

    // Two units of one name are reported as such (ORM057), so only the first of them is counted.
    private static IEnumerable<NamespaceType> Records(NamespaceUnits scope) =>
        scope
            .Units.GroupBy(x =>
                (Group: x.Unit.Group?.PropertyName, Method: Naming.ToPascalCase(x.Unit.Name))
            )
            .Select(x => x.First())
            .SelectMany(x =>
                x.Unit.Records.Select(record => new NamespaceType(
                    record,
                    $"a result of {(x.Unit.IsMutation ? "mutation" : "query")} '{x.Unit.Name}'",
                    LocationOf(x),
                    TypeOrigin.Other
                )
                {
                    Unit = x,
                })
            );

    private static LocationInfo LocationOf(PlacedUnit placed) =>
        placed.Unit.NameLocation ?? InFile(placed.FilePath);

    private static LocationInfo InFile(string filePath) => new(filePath, default, default);
}

/// <summary>What a type of a namespace is made for.</summary>
internal enum TypeOrigin
{
    Entity,
    Group,
    Other,
}

/// <summary>A type that the generator writes in a namespace.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is, for a message.</param>
/// <param name="Location">Where what it is made for is named.</param>
/// <param name="Origin">What it is made for.</param>
internal sealed record NamespaceType(
    string Name,
    string Description,
    LocationInfo Location,
    TypeOrigin Origin
)
{
    /// <summary>The entity or record that was declared by the name; null for a type that is named after another thing.</summary>
    public WithheldType? Declared { get; init; }

    /// <summary>The unit whose result it is, or null.</summary>
    public PlacedUnit? Unit { get; init; }
}
