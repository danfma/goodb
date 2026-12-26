namespace Goodb.Migrations.Translation;

/// <summary>A column as it was and as it is to be.</summary>
internal sealed record ColumnPair(PhysicalColumn Before, PhysicalColumn After)
{
    /// <summary>The columns that a table keeps, paired by the members that they are.</summary>
    public static IReadOnlyList<ColumnPair> Of(
        PhysicalTable before,
        PhysicalTable after,
        MemberOrigins origins
    )
    {
        var pairs = new List<ColumnPair>();

        foreach (var column in after.Columns)
        {
            if (
                origins.Before(new(after.Id, column.Member)) is { } was
                && Counterpart(was, column) is { } old
            )
            {
                pairs.Add(new ColumnPair(old, column));
            }
        }

        return pairs;

        // The column of the member that held the same part of the key, under the name that the part had then.
        PhysicalColumn? Counterpart(string member, PhysicalColumn column)
        {
            var columns = before.Columns.Where(x => x.Member == member).ToList();
            var same = columns.FirstOrDefault(x => x.Part == column.Part);

            if (same is not null || column.Part.Length == 0)
            {
                return same;
            }

            var target = after.ForeignKeys.FirstOrDefault(x => x.Member == column.Member)?.TargetId;

            return target is { } id && origins.Before(new(id, column.Part)) is { } part
                ? columns.FirstOrDefault(x => x.Part == part)
                : null;
        }
    }
}
