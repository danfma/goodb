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
        "RequireTransactionForLock",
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

    /// <summary>
    /// The units that C# would refuse for their names: one named as the class or the group that holds it or as a member
    /// of that group, each of one name but the first, and those of a group that has no property. One that only hides a
    /// member of the session is written.
    /// </summary>
    public static IEnumerable<PlacedUnit> Refused(NamespaceUnits scope)
    {
        var loose = LooseUnits(scope);

        return NamedAsTheirClass(scope, loose)
            .Concat(Repeated(loose).Select(x => x.Later))
            .Concat(scope.Groups.SelectMany(x => RefusedOfGroup(scope, x)));
    }

    private static IEnumerable<PlacedUnit> RefusedOfGroup(
        NamespaceUnits scope,
        IEnumerable<PlacedUnit> units
    )
    {
        var group = units.First().Unit.Group!.Value;

        return scope.IsNamedAsItsClass(group)
            ? units
            : NamedAsAMember(group, units).Concat(Repeated(units).Select(x => x.Later));
    }

    private static List<PlacedUnit> LooseUnits(NamespaceUnits scope) =>
        [.. scope.Units.Where(x => x.Unit.Group is null && HasMethodName(x))];

    private static IEnumerable<PlacedUnit> NamedAsTheirClass(
        NamespaceUnits scope,
        IEnumerable<PlacedUnit> units
    ) => units.Where(x => MethodName(x) == scope.ClassOf(x.Unit));

    // What the struct of the group has already, itself included.
    private static IEnumerable<PlacedUnit> NamedAsAMember(
        GroupName group,
        IEnumerable<PlacedUnit> units
    ) => units.Where(x => StructMembers.Contains(MethodName(x)) || MethodName(x) == group.TypeName);

    // Every unit of a name but the first one, with that one.
    private static IEnumerable<(PlacedUnit First, PlacedUnit Later)> Repeated(
        IEnumerable<PlacedUnit> units
    ) =>
        units
            .GroupBy(MethodName, System.StringComparer.Ordinal)
            .SelectMany(x => x.Skip(1), (named, later) => (named.First(), later));

    // The units outside any group are all extension methods of the session, queries and mutations alike.
    private static IEnumerable<DiagnosticInfo> CheckSessionUnits(NamespaceUnits scope)
    {
        var units = LooseUnits(scope);

        return NamedAsTheirClass(scope, units)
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
                Repeated(units)
                    .Select(x =>
                        Report(
                            DiagnosticDescriptors.DuplicateUnit,
                            x.Later,
                            x.First.Unit.Name,
                            x.Later.Unit.Name,
                            MethodName(x.Later)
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
        var taken = takenByEntity ?? (scope.IsNamedAsItsClass(group) ? scope.DeclaringClass : null);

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
        NamedAsAMember(group, units)
            .Select(x =>
                Report(DiagnosticDescriptors.ReservedUnitName, x, x.Unit.Name, group, MethodName(x))
            );

    private static IEnumerable<DiagnosticInfo> CheckDuplicateUnits(
        GroupName group,
        List<PlacedUnit> units
    ) =>
        Repeated(units)
            .Select(x =>
                Report(
                    DiagnosticDescriptors.DuplicateGroupUnit,
                    x.Later,
                    group,
                    MethodName(x.Later)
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
