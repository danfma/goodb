using Goodb.SourceGeneration.Schema;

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
                && before.Column(was) is { } old
            )
            {
                pairs.Add(new ColumnPair(old, column));
            }
        }

        return pairs;
    }

    /// <summary>Why no database is given SQL for this change, or null.</summary>
    public string? Problem
    {
        get
        {
            var (before, after) = (Before.Definition, After.Definition);

            if (before.IsGenerated != after.IsGenerated)
            {
                return $"'{After.Member}' gains or loses '@generated'; write it with 'declare'";
            }

            return TypeWidening.Allows(before.DslType.Name, after.DslType.Name)
                ? null
                : $"'{After.Member}' does not widen from {before.DslType.Name} to "
                    + $"{after.DslType.Name}; write it with 'declare'";
        }
    }
}
