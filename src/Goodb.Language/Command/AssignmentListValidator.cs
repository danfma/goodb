using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks the assignments of an insert or update as a whole, so that its statement is one a database takes: there is
/// at least one (ORM059), none writes a column twice (ORM028), and an insert writes every column that needs a value
/// (ORM026).
/// </summary>
internal static class AssignmentListValidator
{
    public static IReadOnlyList<DiagnosticInfo> Problems(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (command.Kind == CommandKind.Delete)
        {
            return [];
        }

        if (command.Assignments.Count == 0 && !command.LeavesAssignmentsOut)
        {
            var block = command.Kind == CommandKind.Insert ? "insert" : "set";

            // The command of a 'with' binding has no name of its own: its entity stands for it.
            var named = command.NameLocation ?? command.RootLocation!;

            return [Report(DiagnosticDescriptors.NothingAssigned, named, command.Name, block)];
        }

        var repeated = command
            .Assignments.GroupBy(x => x.Column, System.StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x =>
                Report(
                    DiagnosticDescriptors.DuplicateAssignment,
                    x.ElementAt(1).ColumnLocation!,
                    command.Name,
                    x.Key
                )
            );

        IEnumerable<string> unwritten = command.LeavesAssignmentsOut
            ? []
            : InsertOmissions.Of(command, root, entities, convention).ByNobody;

        var missing = unwritten.Select(x =>
            Report(
                DiagnosticDescriptors.MissingRequiredMember,
                command.RootLocation!,
                root.Model.Name,
                x
            )
        );

        return [.. repeated, .. missing];
    }

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
