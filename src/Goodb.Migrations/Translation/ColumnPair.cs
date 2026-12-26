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

        // The column of the member that held the same part of the key. A part is the members it is read through, under the
        // names they had then; without them, as for a kept column, it is the column of the same name.
        PhysicalColumn? Counterpart(string member, PhysicalColumn column)
        {
            var columns = before.Columns.Where(x => x.Member == member).ToList();

            if (column.Part.Length == 0)
            {
                return columns.FirstOrDefault(x => x.Part.Length == 0);
            }

            if (column.Path.Count == 0 || columns.Any(x => x.Path.Count == 0))
            {
                return columns.FirstOrDefault(x => x.Definition.Name == column.Definition.Name);
            }

            var path = column.Path.Select(x => (x.Entity, Member: origins.Before(x))).ToList();

            return columns.FirstOrDefault(x =>
                x.Path.Select(y => (y.Entity, Member: (string?)y.Member)).SequenceEqual(path)
            );
        }
    }
}
