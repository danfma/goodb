using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What the rules of an index ask of its columns, where a member of its key is computed (106): they are known once the
/// expression is, which a schema has later than the rest and a migration has written.
/// </summary>
internal static class ComputedKeyRules
{
    /// <summary>The problems of an index whose computed members have all an expression; none for another one.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        IndexModel index,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var computed = index.Members.Where(x => x.Computed is not null).ToList();

        if (computed.Count == 0 || computed.Any(x => x.Computed!.Expression is null))
        {
            return [];
        }

        var columns = EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        return RepeatedColumns(entity, index, columns)
            .Concat(NullsOfNone(entity, index, columns, targets, convention));
    }

    // A body that is one column is that column in the index, which has it once.
    private static IEnumerable<DiagnosticInfo> RepeatedColumns(
        EntityModel entity,
        IndexModel index,
        Dictionary<string, IReadOnlyList<string>> columns
    )
    {
        var brought = index
            .Members.Where(x => x.Computed is null && x.Call is null)
            .Concat(index.Include.Where(x => x.Computed is null))
            .SelectMany(x => ColumnsOf(x.Name, columns).Select(y => (Column: y, x.Name)))
            .ToList();

        foreach (var member in index.Members)
        {
            if (
                member.Computed?.Expression is not NameExpression name
                || !columns.TryGetValue(name.Path, out var own)
            )
            {
                continue;
            }

            if (brought.FirstOrDefault(x => own.Contains(x.Column)) is { Name: { } holder })
            {
                yield return IndexRules.Unusable(
                    entity,
                    member,
                    $"it is the column of '{name.Path}', which the index has already by '{holder}'"
                );
            }

            brought.AddRange(own.Select(x => (x, member.Name)));
        }
    }

    private static IEnumerable<DiagnosticInfo> NullsOfNone(
        EntityModel entity,
        IndexModel index,
        Dictionary<string, IReadOnlyList<string>> columns,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (!index.AreNullsSame)
        {
            return [];
        }

        var nullable = EntityColumns.NullableColumns(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        return index
            .Members.SelectMany(x => x.ReadNames)
            .SelectMany(x => ColumnsOf(x, columns))
            .Any(nullable.Contains)
            ? []
            : [IndexRules.NullsOfNone(entity, index)];
    }

    // 'day.month' reads the column of 'day', and a name of nothing is told of elsewhere.
    private static IReadOnlyList<string> ColumnsOf(
        string name,
        Dictionary<string, IReadOnlyList<string>> columns
    ) =>
        columns.TryGetValue(name, out var found) ? found
        : columns.TryGetValue(PartName.MemberOf(name), out var ofMember) ? ofMember
        : Array.Empty<string>();
}
