using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// The names that groups may not take (022 FR-010). The C# compiler refuses most of these too, but in terms of
/// the generated code.
/// </summary>
internal static class GroupNameRules
{
    // What `session.<name>` already means; a test holds this against ISession.
    private static readonly HashSet<string> SessionMembers = new(System.StringComparer.Ordinal)
    {
        "Dialect",
        "GetAsync",
        "QueryAsync",
        "QuerySingleOrDefaultAsync",
        "ExecuteCommandAsync",
        "ExecuteWriteAsync",
        "BeginTransactionAsync",
        "JoinOrBeginTransactionAsync",
        "DisposeAsync",
        "Equals",
        "GetHashCode",
        "GetType",
        "ToString",
    };

    // What the group struct already has: its own `Session`, and what every struct inherits.
    private static readonly HashSet<string> StructMembers = new(System.StringComparer.Ordinal)
    {
        "Session",
        "Equals",
        "GetHashCode",
        "GetType",
        "ToString",
    };

    public static IEnumerable<DiagnosticInfo> Check(NamespaceUnits scope) =>
        scope.Groups.SelectMany(x => CheckGroup(scope, x.ToList()));

    private static IEnumerable<DiagnosticInfo> CheckGroup(
        NamespaceUnits scope,
        List<PlacedUnit> units
    )
    {
        var group = units[0].Unit.Group!.Value;
        var filePath = units[0].FilePath;

        return CheckLooseUnits(scope, group)
            .Concat(CheckTypeNames(scope, group, filePath))
            .Concat(CheckSessionMembers(group, filePath))
            .Concat(CheckReservedUnitNames(group, units))
            .Concat(CheckDuplicateUnits(group, units));
    }

    private static IEnumerable<DiagnosticInfo> CheckLooseUnits(
        NamespaceUnits scope,
        GroupName group
    ) =>
        scope
            .Units.Where(x =>
                x.Unit.Group is null && Naming.ToPascalCase(x.Unit.Name) == group.PropertyName
            )
            .Take(1)
            .Select(x =>
                Report(DiagnosticDescriptors.GroupNamedLikeUnit, x.FilePath, group, x.Unit.Name)
            );

    private static IEnumerable<DiagnosticInfo> CheckTypeNames(
        NamespaceUnits scope,
        GroupName group,
        string filePath
    )
    {
        var takenByEntity = new[] { group.TypeName, scope.DeclaringClass }.FirstOrDefault(
            scope.Entities.Contains
        );

        // A member cannot have the name of the class that declares it.
        var taken =
            takenByEntity
            ?? (group.PropertyName == scope.DeclaringClass ? scope.DeclaringClass : null);

        if (taken is not null)
        {
            yield return Report(DiagnosticDescriptors.GroupTypeNameTaken, filePath, group, taken);
        }
    }

    private static IEnumerable<DiagnosticInfo> CheckSessionMembers(GroupName group, string filePath)
    {
        if (SessionMembers.Contains(group.PropertyName))
        {
            yield return Report(
                DiagnosticDescriptors.GroupHidesSessionMember,
                filePath,
                group,
                group.PropertyName
            );
        }
    }

    private static IEnumerable<DiagnosticInfo> CheckReservedUnitNames(
        GroupName group,
        List<PlacedUnit> units
    ) =>
        units
            .Select(x => (Placed: x, MethodName: Naming.ToPascalCase(x.Unit.Name)))
            .Where(x => StructMembers.Contains(x.MethodName) || x.MethodName == group.TypeName)
            .Select(x =>
                Report(
                    DiagnosticDescriptors.ReservedUnitName,
                    x.Placed.FilePath,
                    x.Placed.Unit.Name,
                    group,
                    x.MethodName
                )
            );

    // Every unit of a name but the first one.
    private static IEnumerable<DiagnosticInfo> CheckDuplicateUnits(
        GroupName group,
        List<PlacedUnit> units
    ) =>
        units
            .GroupBy(x => Naming.ToPascalCase(x.Unit.Name), System.StringComparer.Ordinal)
            .SelectMany(x =>
                x.Skip(1)
                    .Select(unit =>
                        Report(
                            DiagnosticDescriptors.DuplicateGroupUnit,
                            unit.FilePath,
                            group,
                            x.Key
                        )
                    )
            );

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        string filePath,
        params string[] args
    ) =>
        new(
            descriptor,
            new LocationInfo(filePath, default, default),
            new EquatableArray<string>(args)
        );
}
