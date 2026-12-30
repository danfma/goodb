using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks the assignments of an insert or update as a whole, so that its statement is one a database takes: there is
/// at least one (ORM059), none writes a target twice (ORM028), reference part assignments are complete and not mixed
/// with whole assignment (ORM636), and an insert writes every column that needs a value (ORM026).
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
            .Assignments.GroupBy(x => x.WrittenTarget, System.StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x =>
                Report(
                    DiagnosticDescriptors.DuplicateAssignment,
                    x.ElementAt(1).PartLocation ?? x.ElementAt(1).ColumnLocation!,
                    command.Name,
                    x.Key
                )
            );

        var partProblems = command.LeavesAssignmentsOut
            ? []
            : ReferencePartProblems(command.Assignments, command.Alias, root, entities, convention);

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

        return [.. repeated, .. partProblems, .. missing];
    }

    /// <summary>
    /// Checks mixing of whole and part assignments and completeness of own parts for any reference written by parts
    /// in <paramref name="assignments"/> (<c>ORM636</c>, 086).
    /// </summary>
    public static IEnumerable<DiagnosticInfo> ReferencePartProblems(
        IReadOnlyList<Assignment> assignments,
        string alias,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        foreach (var group in assignments.GroupBy(x => x.Column, System.StringComparer.Ordinal))
        {
            if (ValidateReferenceParts(group, alias, root, entities, convention) is { } problem)
            {
                yield return problem;
            }
        }
    }

    private static DiagnosticInfo? ValidateReferenceParts(
        IGrouping<string, Assignment> group,
        string alias,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var partAssignments = group.Where(x => x.IsPartAssignment).ToList();

        if (partAssignments.Count == 0)
        {
            return null;
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == group.Key
        );

        if (reference is null || entities.Target(root, reference) is null)
        {
            return null;
        }

        if (group.Any(x => !x.IsPartAssignment))
        {
            var firstPart = partAssignments[0];

            return Report(
                DiagnosticDescriptors.InvalidReferencePartAssignment,
                firstPart.PartLocation ?? firstPart.ColumnLocation ?? firstPart.Location,
                $"'{reference.Name}' cannot be assigned both whole and by parts"
            );
        }

        var own = entities.ColumnsOf(root, reference, convention).Own();

        if (own.Count == 0)
        {
            return null;
        }

        return MissingOwnPartsProblem(
            reference,
            partAssignments,
            own,
            alias,
            root,
            entities,
            convention
        );
    }

    private static DiagnosticInfo? MissingOwnPartsProblem(
        ReferenceModel reference,
        List<Assignment> partAssignments,
        IReadOnlyList<ReferenceColumn> own,
        string alias,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var covered = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var assignment in partAssignments)
        {
            var resolved = ReferenceAssignmentShape.ResolvePart(
                root,
                reference,
                assignment.PartPath,
                entities,
                convention,
                alias
            );

            if (resolved.OwnColumn is not { } col)
            {
                return null;
            }

            covered.Add(col.Column);
        }

        var missing = own.Where(x => !covered.Contains(x.Column)).ToList();

        if (missing.Count == 0)
        {
            return null;
        }

        var names = string.Join(
            ", ",
            missing.Select(x => $"'{alias}.{reference.Name}.{string.Join(".", x.Path)}'")
        );

        var firstPart = partAssignments[0];

        return Report(
            DiagnosticDescriptors.InvalidReferencePartAssignment,
            firstPart.ColumnLocation ?? firstPart.Location,
            $"'{reference.Name}' is assigned by parts, so every own part must be assigned; missing {names}"
        );
    }

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
