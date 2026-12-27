using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks the <c>on conflict</c> of an insert as a whole (023). The values its block assigns are checked like any
/// other assignment.
/// </summary>
internal sealed class ConflictClauseValidator(
    CommandModel command,
    ConflictClause conflict,
    CatalogEntity root,
    EntityCatalog entities
)
{
    private readonly EntityModel _entity = root.Model;

    public IReadOnlyList<DiagnosticInfo> Problems() =>
        [
            .. RowName(),
            .. Target(),
            .. PositionLeftOut(),
            .. conflict.IsIgnore ? Ignored() : Updated(),
        ];

    // The database calls the row an insert proposed 'excluded'.
    private IEnumerable<DiagnosticInfo> RowName()
    {
        if (!conflict.IsIgnore && command.Alias == "excluded")
        {
            yield return Unsupported("an upsert cannot call its row 'excluded'");
        }
    }

    private IEnumerable<DiagnosticInfo> Target()
    {
        var keys = UniqueKeys.Of(_entity);

        // Only which columns are the same counts, so the convention of their names does not.
        var columnsByMember = EntityColumns.ColumnsByMember(
            _entity,
            x => entities.ColumnsOf(root, x, NamingConvention.Verbatim),
            NamingConvention.Verbatim
        );

        var named = UniqueKeys.Columns(conflict.Key, columnsByMember);

        var isKey =
            conflict.Key.Distinct().Count() == conflict.Key.Count
            && keys.Any(x => named.SetEquals(UniqueKeys.Columns(x, columnsByMember)));

        if (!isKey)
        {
            var existing = keys.Select(x => "(" + string.Join(", ", x) + ")").Distinct().ToList();

            yield return Report(
                DiagnosticDescriptors.ConflictTargetIsNotAKey,
                command.Name,
                string.Join(", ", conflict.Key),
                _entity.Name,
                existing.Count == 0 ? "no key" : string.Join(", ", existing)
            );
        }
    }

    // The next position of an owner is one that none of its elements has.
    private IEnumerable<DiagnosticInfo> PositionLeftOut()
    {
        // The member may be one that the parser did not take.
        if (command.LeavesAssignmentsOut)
        {
            yield break;
        }

        var leftOut = InsertOmissions
            .Of(command, _entity, entities.PositionsOf(root))
            .ByPosition.Select(x => x.Position.Member);

        var computed = conflict.Key.FirstOrDefault(leftOut.Contains);

        if (computed is not null)
        {
            yield return Report(
                DiagnosticDescriptors.ConflictOverNextPosition,
                command.Name,
                computed
            );
        }
    }

    // Without the row there is nothing to tell an optional member that is missing from a row that existed.
    private IEnumerable<DiagnosticInfo> Ignored()
    {
        if (command.Returning?.LoneOptionalMember(_entity) is { } member)
        {
            yield return Unsupported(
                $"'returning' of the optional member '{member.Name}' after 'ignore' could not tell a missing value from a row that existed; return the row or a projection"
            );
        }
    }

    private IEnumerable<DiagnosticInfo> Updated()
    {
        if (conflict.Assignments.Count == 0 && !conflict.LeavesAssignmentsOut)
        {
            yield return Report(DiagnosticDescriptors.NothingAssigned, command.Name, "update");
        }

        var assigned = conflict.Assignments.Select(x => x.Column).ToList();

        foreach (var member in assigned.Distinct().Where(x => conflict.Key.Contains(x)))
        {
            yield return Report(DiagnosticDescriptors.ConflictKeyAssigned, command.Name, member);
        }

        foreach (var repeated in assigned.GroupBy(x => x).Where(x => x.Count() > 1))
        {
            yield return Report(
                DiagnosticDescriptors.DuplicateAssignment,
                command.Name,
                repeated.Key
            );
        }
    }

    private DiagnosticInfo Unsupported(string reason) =>
        Report(DiagnosticDescriptors.UnsupportedUpsert, $"Mutation '{command.Name}': {reason}");

    private DiagnosticInfo Report(DiagnosticDescriptor descriptor, params string[] args) =>
        new(descriptor, conflict.Location, new EquatableArray<string>(args));
}
