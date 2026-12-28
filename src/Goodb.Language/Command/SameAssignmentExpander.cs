using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Expands <c>else update same [except …]</c> in the model (083 FR-005..FR-007), copying the exact
/// <see cref="Assignment"/> nodes from the <c>insert</c> so every downstream diagnostic points at what the user wrote.
/// </summary>
internal static class SameAssignmentExpander
{
    /// <summary>
    /// Returns <paramref name="command"/> with <c>same</c> expanded into <see cref="ConflictClause.Assignments"/>,
    /// reporting <c>ORM591</c> for any <c>except</c> member that would not be copied anyway or is assigned by the block.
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

        if (command.Conflict is not { IsUpdate: true, CopiesAssignments: true, IsForAnyKey: false } conflict)
        {
            return command;
        }

        var entity = root.Model;
        var primaryKey = PrimaryKeyColumns(root, entities, convention);
        var target = ColumnsOf(conflict.Key, root, entities, convention);

        var blockAssigned = new HashSet<string>(
            conflict.Assignments.Select(x => x.Column),
            StringComparer.Ordinal
        );

        var copyable = new List<Assignment>();
        var copyableNames = new HashSet<string>(StringComparer.Ordinal);
        var skippedReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var seenInInsert = new HashSet<string>(StringComparer.Ordinal);

        foreach (var assignment in command.Assignments)
        {
            if (!seenInInsert.Add(assignment.Column))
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
                Report(diagnostics, command, item, "it is already named in 'except'");
                isValid = false;
                continue;
            }

            if (blockAssigned.Contains(item.Name))
            {
                Report(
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

                Report(diagnostics, command, item, reason);
                isValid = false;
            }
        }

        var expanded = new List<Assignment>();

        foreach (var assignment in copyable)
        {
            if (!excluded.Contains(assignment.Column) && !blockAssigned.Contains(assignment.Column))
            {
                expanded.Add(assignment);
            }
        }

        var copiedCount = expanded.Count;
        expanded.AddRange(conflict.Assignments);

        return command with
        {
            Conflict = conflict with
            {
                Assignments = new EquatableArray<Assignment>([.. expanded]),
                CopiedAssignmentCount = copiedCount,
            },
        };
    }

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

    private static void Report(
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
        new(
            entities.KeyOf(root, convention).Columns.Select(x => x.Column),
            StringComparer.Ordinal
        );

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
