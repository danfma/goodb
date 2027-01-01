using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// What is said of a name from before <c>group</c> that is written after it (<c>ORM617</c>), and which of them
/// <c>from x in g</c> may give to a row of the group: only that of the row that was grouped (#432). Any other would read
/// another row than it says.
/// </summary>
internal static class NamesBeforeGroup
{
    /// <summary>Why the name after <c>from</c> is refused, or null where it is a new one or that of the grouped row.</summary>
    public static string? RefusalOfRow(GroupSymbol group, QueryBlockModel query)
    {
        var name = query.Alias;

        if (!group.HadBefore(name) || name == group.GroupedRow?.Name)
        {
            return null;
        }

        if (group.GroupedRow is not { } grouped)
        {
            return $"'{name}' was before 'group', and '{group.Name}' holds what 'group {{ … }}' names; use a new name";
        }

        if (!group.PreGroupRows.TryGetValue(name, out var row))
        {
            return $"'{name}' was declared before 'group', and '{group.Name}' holds the rows of '{grouped.Name}'; use a new name, or include it in 'group {{ … }}' to read it from '{group.Name}'";
        }

        var read = query
            .Expressions.OfType<NameExpression>()
            .Where(x => x.Segments.Count > 1 && x.Segments[0].Text == name)
            .Select(x => x.Segments[1].Text);

        return $"'{name}' was another row before 'group', and '{group.Name}' holds the rows of '{grouped.Name}'; use a new name, or group what you need of both, as in '{Shape(group, grouped, row, read)}'";
    }

    /// <summary>What is said where <paramref name="name"/>, which was before the group, is read after it.</summary>
    public static string RefusalOfRead(GroupSymbol group, string name, string? member)
    {
        if (!group.PreGroupRows.TryGetValue(name, out var row))
        {
            return $"'{name}' was declared before 'group'; include it in 'group {{ … }}' to read it from '{group.Name}', or make it a key of 'by'";
        }

        if (name == group.GroupedRow?.Name)
        {
            return $"'{name}' was before 'group'; read it through 'from {name} in {group.Name}' or make it a key of 'by'";
        }

        return group.GroupedRow is { } grouped
            ? $"'{name}' was before 'group', and '{group.Name}' holds the rows of '{grouped.Name}'; group what you need of both, as in '{Shape(group, grouped, row, member is null ? [] : [member])}', or make it a key of 'by'"
            : $"'{name}' was before 'group'; include what you need of it in 'group {{ … }}' to read it from '{group.Name}', or make it a key of 'by'";
    }

    // With a place for what is read of the grouped row, and what was read of the other, as far as it has it and a group can
    // keep it.
    private static string Shape(
        GroupSymbol group,
        RowSymbol grouped,
        RowSymbol row,
        IEnumerable<string> read
    )
    {
        var kept = read.Distinct().Where(x => IsKept(row, x)).DefaultIfEmpty("…");
        var members = kept.Select(x => MemberOf(row, x)).Prepend(MemberOf(grouped, "…"));

        return $"group {{ {string.Join("; ", members)} }} by … into {group.Name}";
    }

    private static string MemberOf(RowSymbol row, string member) =>
        $"{row.Name}{(row.IsOptional ? "?." : ".")}{member}";

    private static bool IsKept(RowSymbol row, string member)
    {
        var model = row.Entity.Model;

        return row.Entity.HasMember(member)
            && model.PlaceOf(member) is null
            && model.References.All(x => x.Name != member || x.Kind == ReferenceKind.Ref);
    }
}
