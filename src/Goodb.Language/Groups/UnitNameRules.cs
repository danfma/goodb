using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// The names that units and groups may not take (022 FR-010), over all the files of a namespace. The C# compiler
/// refuses most of these too, but in terms of the generated code.
/// </summary>
internal static class UnitNameRules
{
    // What `session.<name>` already means; a test holds this against ISession.
    private static readonly HashSet<string> SessionMembers = new(System.StringComparer.Ordinal)
    {
        "Dialect",
        "GetAsync",
        "QueryAsync",
        "QueryListAsync",
        "QuerySingleOrDefaultAsync",
        "ExecuteCommandAsync",
        "ExecuteWriteAsync",
        "ExecuteBatchAsync",
        "BeginTransactionAsync",
        "JoinOrBeginTransactionAsync",
        "BeginCheckpointAsync",
        "RequireTransactionForCheckpoint",
        "ForbidCommit",
        "SessionValues",
        "RequirePolicies",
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
        scope
            .Units.Where(x => !HasMethodName(x))
            .Select(ReportNoName)
            .Concat(CheckSessionUnits(scope))
            .Concat(scope.Groups.SelectMany(x => CheckGroup(scope, x.ToList())));

    // The units outside any group are all extension methods of the session, queries and mutations alike.
    private static IEnumerable<DiagnosticInfo> CheckSessionUnits(NamespaceUnits scope)
    {
        var units = scope.Units.Where(x => x.Unit.Group is null && HasMethodName(x)).ToList();

        return units
            .Where(x => MethodName(x) == scope.ClassOf(x.Unit))
            .Select(x =>
                ReportUnusable(
                    x,
                    $"a member cannot have the name of '{scope.ClassOf(x.Unit)}', the class that holds it"
                )
            )
            .Concat(
                units
                    .Where(x => SessionMembers.Contains(MethodName(x)))
                    .Select(x =>
                        Report(
                            DiagnosticDescriptors.UnitHidesSessionMember,
                            x,
                            x.Unit.Name,
                            MethodName(x)
                        )
                    )
            )
            .Concat(
                units
                    .GroupBy(MethodName, System.StringComparer.Ordinal)
                    .SelectMany(x =>
                        x.Skip(1)
                            .Select(unit =>
                                Report(
                                    DiagnosticDescriptors.DuplicateUnit,
                                    unit,
                                    x.First().Unit.Name,
                                    unit.Unit.Name,
                                    x.Key
                                )
                            )
                    )
            );
    }

    private static IEnumerable<DiagnosticInfo> CheckGroup(
        NamespaceUnits scope,
        List<PlacedUnit> units
    )
    {
        var group = units[0].Unit.Group!.Value;
        var first = units[0];

        return CheckLooseUnits(scope, group)
            .Concat(CheckTypeNames(scope, group, first))
            .Concat(CheckSessionMembers(group, first))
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
            .Select(x => Report(DiagnosticDescriptors.GroupNamedLikeUnit, x, group, x.Unit.Name));

    private static IEnumerable<DiagnosticInfo> CheckTypeNames(
        NamespaceUnits scope,
        GroupName group,
        PlacedUnit first
    )
    {
        var takenByEntity = new[] { group.TypeName, scope.DeclaringClass }.FirstOrDefault(
            scope.Entities.ContainsKey
        );

        // A member cannot have the name of the class that declares it.
        var taken =
            takenByEntity
            ?? (group.PropertyName == scope.DeclaringClass ? scope.DeclaringClass : null);

        if (taken is not null)
        {
            yield return AtGroup(DiagnosticDescriptors.GroupTypeNameTaken, first, group, taken);
        }
    }

    private static IEnumerable<DiagnosticInfo> CheckSessionMembers(
        GroupName group,
        PlacedUnit first
    )
    {
        if (SessionMembers.Contains(group.PropertyName))
        {
            yield return AtGroup(
                DiagnosticDescriptors.GroupHidesSessionMember,
                first,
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
                    x.Placed,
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
                        Report(DiagnosticDescriptors.DuplicateGroupUnit, unit, group, x.Key)
                    )
            );

    private static string MethodName(PlacedUnit placed) => Naming.ToPascalCase(placed.Unit.Name);

    private static bool HasMethodName(PlacedUnit placed) =>
        GeneratedName.IsIdentifier(MethodName(placed));

    private static DiagnosticInfo ReportNoName(PlacedUnit placed) =>
        ReportUnusable(placed, "it leaves no C# name");

    private static DiagnosticInfo ReportUnusable(PlacedUnit placed, string problem) =>
        Report(
            DiagnosticDescriptors.NameCSharpCannotTake,
            placed,
            placed.Unit.Name,
            placed.Unit.IsMutation ? "a mutation" : "a query",
            problem,
            "rename it"
        );

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        PlacedUnit placed,
        params string[] args
    ) =>
        new(
            descriptor,
            placed.Unit.NameLocation ?? new LocationInfo(placed.FilePath, default, default),
            new EquatableArray<string>(args)
        );

    // For what is wrong with the name of a group, which every one of its units carries.
    private static DiagnosticInfo AtGroup(
        DiagnosticDescriptor descriptor,
        PlacedUnit first,
        params string[] args
    ) => new(descriptor, first.Unit.GroupLocation!, new EquatableArray<string>(args));
}
