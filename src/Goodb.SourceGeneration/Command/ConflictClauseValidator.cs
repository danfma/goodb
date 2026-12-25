using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks the <c>on conflict</c> of an insert as a whole (023). The values its block assigns are checked like any
/// other assignment.
/// </summary>
internal sealed class ConflictClauseValidator(
    CommandModel command,
    ConflictClause conflict,
    CatalogEntity root
)
{
    private readonly EntityModel _entity = root.Model;

    public IReadOnlyList<DiagnosticInfo> Problems() =>
        [.. RowName(), .. Target(), .. conflict.IsIgnore ? Ignored() : Updated()];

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
        var keys = ConflictKeys.Of(_entity);

        var isKey = keys.Any(x =>
            x.Count == conflict.Key.Count
            && new HashSet<string>(x, System.StringComparer.Ordinal).SetEquals(conflict.Key)
        );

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

    // Without the row there is nothing to tell an optional member that is missing from a row that existed.
    private IEnumerable<DiagnosticInfo> Ignored()
    {
        if (
            command.Returning is { Kind: ReturningKind.Scalar } returning
            && _entity.Properties.Any(x => x.Name == returning.Members[0].Name && x.IsNullable)
        )
        {
            yield return Unsupported(
                $"'returning' of the optional member '{returning.Members[0].Name}' after 'ignore' could not tell a missing value from a row that existed; return the row or a projection"
            );
        }
    }

    private IEnumerable<DiagnosticInfo> Updated()
    {
        if (_entity.Properties.FirstOrDefault(x => x.IsConcurrency) is { } version)
        {
            yield return Report(
                DiagnosticDescriptors.ConflictUpdateOfVersionedEntity,
                command.Name,
                _entity.Name,
                version.Name
            );
        }

        if (conflict.Assignments.Count == 0)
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
