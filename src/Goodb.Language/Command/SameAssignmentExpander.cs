using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Expands <c>else update same [except …]</c> (083 FR-005..FR-007) and <c>else insert same [except …]</c>
/// (083 FR-008) in the model, copying the exact <see cref="Assignment"/> nodes so every downstream diagnostic
/// points at what the user wrote.
/// </summary>
internal static class SameAssignmentExpander
{
    /// <summary>
    /// Returns <paramref name="command"/> with <c>same</c> expanded, reporting <c>ORM591</c> for any <c>except</c>
    /// member that has no effect and <c>ORM593</c> for any stored-row assignment copied into <c>else insert</c>.
    /// </summary>
    public static CommandModel Expand(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        out bool isValid
    )
    {
        isValid = true;

        if (
            command.Conflict
            is not { IsUpdate: true, CopiesAssignments: true, IsForAnyKey: false } conflict
        )
        {
            return command;
        }

        return conflict.IsFromUpdate
            ? ExpandIntoInsert(
                command,
                conflict,
                root,
                entities,
                convention,
                diagnostics,
                out isValid
            )
            : ExpandIntoUpdate(
                command,
                conflict,
                root,
                entities,
                convention,
                diagnostics,
                out isValid
            );
    }

    private static CommandModel ExpandIntoUpdate(
        CommandModel command,
        ConflictClause conflict,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        out bool isValid
    )
    {
        isValid = true;

        var primaryKey = PrimaryKeyColumns(root, entities, convention);
        var target = ColumnsOf(conflict.Key, root, entities, convention);

        var blockAssignedTargets = new HashSet<string>(
            conflict.Assignments.Select(x => x.WrittenTarget),
            StringComparer.Ordinal
        );

        var blockAssignedColumns = new HashSet<string>(
            conflict.Assignments.Select(x => x.Column),
            StringComparer.Ordinal
        );

        var blockAssignedWhole = new HashSet<string>(
            conflict.Assignments.Where(x => !x.IsPartAssignment).Select(x => x.Column),
            StringComparer.Ordinal
        );

        var copyable = new List<Assignment>();
        var copyableNames = new HashSet<string>(StringComparer.Ordinal);
        var skippedReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var seenInInsert = new HashSet<string>(StringComparer.Ordinal);

        foreach (var assignment in command.Assignments)
        {
            if (!seenInInsert.Add(assignment.WrittenTarget))
            {
                continue;
            }

            if (assignment.Overwrite is not null)
            {
                skippedReasons[assignment.Column] = "it is written with 'overwrite'";
                continue;
            }

            if (target is not null && Writes(assignment.Column, target, root, entities, convention))
            {
                skippedReasons[assignment.Column] = "it is in 'matched by'";
                continue;
            }

            if (
                primaryKey.Count > 0
                && Writes(assignment.Column, primaryKey, root, entities, convention)
            )
            {
                skippedReasons[assignment.Column] = "it is part of the primary key";
                continue;
            }

            copyable.Add(assignment);
            copyableNames.Add(assignment.Column);
        }

        var excluded = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in conflict.Except)
        {
            if (!excluded.Add(item.Name))
            {
                ReportExcept(diagnostics, command, item, "it is already named in 'except'");
                isValid = false;
                continue;
            }

            if (blockAssignedColumns.Contains(item.Name))
            {
                ReportExcept(
                    diagnostics,
                    command,
                    item,
                    "the block assigns it, which already overrides 'same'"
                );
                isValid = false;
                continue;
            }

            if (!copyableNames.Contains(item.Name))
            {
                var reason = ReasonNotCopied(
                    item.Name,
                    skippedReasons,
                    target,
                    primaryKey,
                    root,
                    entities,
                    convention
                );

                ReportExcept(diagnostics, command, item, reason);
                isValid = false;
            }
        }

        var expanded = new List<Assignment>();

        foreach (var assignment in copyable)
        {
            var overridden = assignment.IsPartAssignment
                ? blockAssignedWhole.Contains(assignment.Column)
                    || blockAssignedTargets.Contains(assignment.WrittenTarget)
                : blockAssignedColumns.Contains(assignment.Column);

            if (!excluded.Contains(assignment.Column) && !overridden)
            {
                expanded.Add(assignment with { IsCopied = true });
            }
        }

        expanded.AddRange(conflict.Assignments);

        return command with
        {
            Conflict = conflict with
            {
                Assignments = new EquatableArray<Assignment>([.. expanded]),
            },
        };
    }

    // 083 FR-008: 'else insert same' copies '=' assignments from the update block into the insert.
    // '+=', '-=', '??=', map-key writes, and values reading the stored row are ORM593 unless the block
    // assigns the member or 'except' names it.
    private static CommandModel ExpandIntoInsert(
        CommandModel command,
        ConflictClause conflict,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        out bool isValid
    )
    {
        isValid = true;

        var matchedCount = conflict.MatchedByAssignmentCount;
        var matchedBy = command.Assignments.Take(matchedCount).ToList();
        var insertBlock = command.Assignments.Skip(matchedCount).ToList();

        var insertBlockTargets = new HashSet<string>(
            insertBlock.Select(x => x.WrittenTarget),
            StringComparer.Ordinal
        );

        var insertBlockColumns = new HashSet<string>(
            insertBlock.Select(x => x.Column),
            StringComparer.Ordinal
        );

        var insertBlockWhole = new HashSet<string>(
            insertBlock.Where(x => !x.IsPartAssignment).Select(x => x.Column),
            StringComparer.Ordinal
        );

        var target = ColumnsOf(conflict.Key, root, entities, convention);
        var primaryKey = PrimaryKeyColumns(root, entities, convention);

        var updateCandidates = new List<Assignment>();
        var updateNames = new HashSet<string>(StringComparer.Ordinal);
        var skippedReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var seenInUpdate = new HashSet<string>(StringComparer.Ordinal);

        foreach (var assignment in conflict.Assignments)
        {
            if (!seenInUpdate.Add(assignment.WrittenTarget))
            {
                continue;
            }

            if (target is not null && Writes(assignment.Column, target, root, entities, convention))
            {
                skippedReasons[assignment.Column] = "it is in 'matched by'";
                continue;
            }

            if (
                primaryKey.Count > 0
                && Writes(assignment.Column, primaryKey, root, entities, convention)
            )
            {
                skippedReasons[assignment.Column] = "it is part of the primary key";
                continue;
            }

            updateCandidates.Add(assignment);
            updateNames.Add(assignment.Column);
        }

        var excluded = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in conflict.Except)
        {
            if (!excluded.Add(item.Name))
            {
                ReportExcept(diagnostics, command, item, "it is already named in 'except'");
                isValid = false;
                continue;
            }

            if (insertBlockColumns.Contains(item.Name))
            {
                ReportExcept(
                    diagnostics,
                    command,
                    item,
                    "the block assigns it, which already overrides 'same'"
                );
                isValid = false;
                continue;
            }

            if (!updateNames.Contains(item.Name))
            {
                var reason = skippedReasons.TryGetValue(item.Name, out var why)
                    ? why
                    : "the update does not assign it";

                ReportExcept(diagnostics, command, item, reason);
                isValid = false;
            }
        }

        var copied = new List<Assignment>();

        foreach (var assignment in updateCandidates)
        {
            var overridden = assignment.IsPartAssignment
                ? insertBlockWhole.Contains(assignment.Column)
                    || insertBlockTargets.Contains(assignment.WrittenTarget)
                : insertBlockColumns.Contains(assignment.Column);

            if (excluded.Contains(assignment.Column) || overridden)
            {
                continue;
            }

            if (ReadsStoredRow(assignment, command.Alias))
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.StoredValueCopiedToInsert,
                        assignment.Location,
                        new EquatableArray<string>([command.Name, command.Alias, assignment.Column])
                    )
                );

                isValid = false;
                continue;
            }

            copied.Add(assignment with { IsCopied = true });
        }

        return command with
        {
            Assignments = new EquatableArray<Assignment>([.. matchedBy, .. copied, .. insertBlock]),
        };
    }

    private static bool ReadsStoredRow(Assignment assignment, string alias) =>
        assignment.Operator != AssignmentOperator.Replace
        || assignment.IsCoalescing
        || assignment.Key is not null
        || (
            assignment.Value is { Kind: CommandValueKind.Computed, Tree: { } tree }
            && tree.DescendantsAndSelf()
                .OfType<NameExpression>()
                .Any(n => n.Segments.Count > 1 && n.Segments[0].Text == alias)
        );

    private static string ReasonNotCopied(
        string member,
        Dictionary<string, string> skippedReasons,
        HashSet<string>? target,
        HashSet<string> primaryKey,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (skippedReasons.TryGetValue(member, out var reason))
        {
            return reason;
        }

        if (target is not null && Writes(member, target, root, entities, convention))
        {
            return "it is in 'matched by'";
        }

        if (primaryKey.Count > 0 && Writes(member, primaryKey, root, entities, convention))
        {
            return "it is part of the primary key";
        }

        return "the insert does not assign it";
    }

    private static void ReportExcept(
        List<DiagnosticInfo> diagnostics,
        CommandModel command,
        ExceptedMember item,
        string reason
    ) =>
        diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.ExceptedMemberNotCopied,
                item.Location,
                new EquatableArray<string>([command.Name, command.Alias, item.Name, reason])
            )
        );

    private static HashSet<string> PrimaryKeyColumns(
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        new(entities.KeyOf(root, convention).Columns.Select(x => x.Column), StringComparer.Ordinal);

    private static HashSet<string>? ColumnsOf(
        IEnumerable<string> members,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var columnsByMember = EntityColumns.ColumnsByMember(
            root.Model,
            x => entities.ColumnsOf(root, x, convention),
            convention
        );

        return UniqueKeys.Columns(
            members,
            x => columnsByMember.TryGetValue(x, out var columns) ? columns : null
        );
    }

    private static bool Writes(
        string member,
        HashSet<string> columns,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        EntityColumns.ToOne(root.Model).FirstOrDefault(x => x.Name == member) is { } reference
            ? entities
                .ColumnsOf(root, reference, convention)
                .Own()
                .Any(x => columns.Contains(x.Column))
            : ColumnsOf([member], root, entities, convention) is { } written
                && written.Overlaps(columns);
}
