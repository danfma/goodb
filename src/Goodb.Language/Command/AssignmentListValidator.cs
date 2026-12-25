using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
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
        EntityModel entity,
        IReadOnlyList<ListPosition> positions
    )
    {
        if (command.Kind == CommandKind.Delete)
        {
            return [];
        }

        if (command.Assignments.Count == 0)
        {
            var block = command.Kind == CommandKind.Insert ? "insert" : "set";

            var named = command.NameLocation ?? command.RootLocation!;

            return [Report(DiagnosticDescriptors.NothingAssigned, named, command.Name, block)];
        }

        var assigned = command.Assignments.Select(x => x.Column).ToList();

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

        var missing =
            command.Kind == CommandKind.Insert
                ? Required(entity)
                    .Except(assigned, System.StringComparer.Ordinal)
                    .Except(
                        SchemaFill.LeftOut(command, positions).Select(x => x.Member),
                        System.StringComparer.Ordinal
                    )
                    .Select(x =>
                        Report(
                            DiagnosticDescriptors.MissingRequiredMember,
                            command.RootLocation!,
                            entity.Name,
                            x
                        )
                    )
                : [];

        return [.. repeated, .. missing];
    }

    // The members and references whose column is NOT NULL and that nothing else fills.
    private static IEnumerable<string> Required(EntityModel entity) =>
        entity
            .Properties.Where(x => !x.IsNullable && x.Fill == MemberFill.None)
            .Select(x => x.Name)
            .Concat(EntityColumns.ToOne(entity).Where(x => x.IsRequired).Select(x => x.Name));

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
