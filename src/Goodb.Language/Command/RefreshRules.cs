using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What <c>refresh</c> may name (099): a materialized view of the project, with a key where it is <c>concurrently</c>.</summary>
internal static class RefreshRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        CommandModel mutation,
        string module,
        EntityCatalog entities
    ) =>
        mutation
            .Preceding.Select(x => x.Command)
            .Append(mutation)
            .Concat(mutation.Following)
            .Where(x => x.Kind == CommandKind.Refresh)
            .SelectMany(x => ProblemsOf(x, mutation.Name, module, entities));

    private static IEnumerable<DiagnosticInfo> ProblemsOf(
        CommandModel refresh,
        string mutation,
        string module,
        EntityCatalog entities
    )
    {
        if (entities.Find(refresh.RootEntity, module) is not { } root)
        {
            return [entities.Unresolved(mutation, refresh.RootEntity, refresh.RootLocation!)];
        }

        var view = root.Model;

        // What makes it says how it is kept, and only who made it may refresh it.
        if (view.IsView && view.IsExternal)
        {
            return
            [
                Problem(
                    refresh.RootLocation,
                    $"'{view.Name}' is an external view, which is refreshed by what makes it; remove the 'refresh'"
                ),
            ];
        }

        if (view.View is not { IsMaterialized: true })
        {
            return
            [
                Problem(
                    refresh.RootLocation,
                    $"'{view.Name}' is not materialized, so its rows are always the present ones; remove the 'refresh'"
                ),
            ];
        }

        return refresh.Concurrently is { } place && !HasKeyOfEveryRow(view)
            ?
            [
                Problem(
                    place,
                    $"'refresh {view.Name} concurrently' needs a 'primary' or a 'unique' without 'where:' in the 'rules' of '{view.Name}'; add one, or remove 'concurrently'"
                ),
            ]
            : [];
    }

    // PostgreSQL finds the row that changed by it, so it has to hold every one.
    private static bool HasKeyOfEveryRow(EntityModel view) =>
        view.Indexes.Any(x => x.IsUnique && x.Where is null);

    private static DiagnosticInfo Problem(LocationInfo? place, string message) =>
        new(DiagnosticDescriptors.InvalidRefresh, place, new EquatableArray<string>([message]));
}
