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
        scope.Groups.SelectMany(x => CheckGroup(scope, x.Key, [.. x]));

    private static IEnumerable<DiagnosticInfo> CheckGroup(
        NamespaceUnits scope,
        string propertyName,
        IReadOnlyList<PlacedUnit> units
    )
    {
        var group = units[0].Unit.Group!.Value;
        var filePath = units[0].FilePath;
        var loose = scope.Units.FirstOrDefault(x =>
            x.Unit.Group is null && Naming.ToPascalCase(x.Unit.Name) == propertyName
        );

        if (loose is not null)
        {
            yield return Report(
                DiagnosticDescriptors.GroupNamedLikeUnit,
                loose.FilePath,
                group.Authored,
                loose.Unit.Name
            );
        }

        var takenType = new[] { group.TypeName, scope.DeclaringClass }.FirstOrDefault(
            scope.Entities.Contains
        );

        if (takenType is not null || propertyName == scope.DeclaringClass)
        {
            yield return Report(
                DiagnosticDescriptors.GroupTypeNameTaken,
                filePath,
                group.Authored,
                takenType ?? scope.DeclaringClass
            );
        }

        if (SessionMembers.Contains(propertyName))
        {
            yield return Report(
                DiagnosticDescriptors.GroupHidesSessionMember,
                filePath,
                group.Authored,
                propertyName
            );
        }

        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var unit in units)
        {
            var methodName = Naming.ToPascalCase(unit.Unit.Name);

            if (StructMembers.Contains(methodName) || methodName == group.TypeName)
            {
                yield return Report(
                    DiagnosticDescriptors.ReservedUnitName,
                    unit.FilePath,
                    unit.Unit.Name,
                    group.Authored,
                    methodName
                );
            }

            if (!seen.Add(methodName))
            {
                yield return Report(
                    DiagnosticDescriptors.DuplicateGroupUnit,
                    unit.FilePath,
                    group.Authored,
                    methodName
                );
            }
        }
    }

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
