using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>The changes of a table for which no database is given SQL, whatever it could run: they are declared.</summary>
internal static class UnwritableChange
{
    /// <summary>Why the primary key of a table has no SQL, or null when it stays.</summary>
    public static string? OfTheKey(PhysicalTable before, PhysicalTable after, MemberOrigins origins)
    {
        var keyWas = after.KeyMembers.Select(x => origins.Before(new(after.Id, x)) ?? "");

        return keyWas.SequenceEqual(before.KeyMembers)
            ? null
            : $"the primary key of \"{after.Table.Name}\" changes; write it with 'declare'";
    }

    /// <summary>
    /// Why a member that stays and is held by other columns than it was has no SQL, or null: nothing says what the new
    /// ones hold.
    /// </summary>
    public static string? OfTheMembers(
        PhysicalTable before,
        PhysicalTable after,
        IReadOnlyList<ColumnPair> pairs,
        MemberOrigins origins
    )
    {
        foreach (var member in after.Columns.GroupBy(x => x.Member))
        {
            if (origins.Before(new(after.Id, member.Key)) is not { } was)
            {
                continue;
            }

            var old = before.Columns.Where(x => x.Member == was).ToList();
            var held = old.Count;
            var isOfAKey = old.Concat(member).Any(x => x.Part.Length > 0);
            var paired = pairs.Count(x => x.After.Member == member.Key);

            if (
                held > 0
                && (held > 1 || member.Count() > 1 || isOfAKey)
                && (paired < held || paired < member.Count())
            )
            {
                return $"'{member.Key}' is held by other columns than it was; write it with 'declare'";
            }
        }

        return null;
    }

    /// <summary>Why a column that a table keeps has no SQL for what it becomes, or null.</summary>
    public static string? OfAColumn(ColumnPair pair)
    {
        var (before, after) = (pair.Before.Definition, pair.After.Definition);

        if (before.IsGenerated != after.IsGenerated)
        {
            return $"'{pair.After.Member}' gains or loses '@generated'; write it with 'declare'";
        }

        if (!TypeWidening.Allows(before.DslType.Name, after.DslType.Name))
        {
            return $"'{pair.After.Member}' does not widen from {before.DslType.Name} to "
                + $"{after.DslType.Name}; write it with 'declare'";
        }

        return ColumnTypeChange.Allows(after.DslType.Name, before.ColumnType, after.ColumnType)
            ? null
            : $"'{pair.After.Member}' takes a type that may refuse or lose values; write it with 'declare'";
    }

    /// <summary>Why a column that a table gains has no SQL, or null.</summary>
    public static string? OfANewColumn(PhysicalColumn column) =>
        column.Definition.PrimaryKey || column.Definition.IsGenerated
            ? $"'{column.Member}' is a key or is numbered by the database; write it with 'declare'"
            : null;
}
