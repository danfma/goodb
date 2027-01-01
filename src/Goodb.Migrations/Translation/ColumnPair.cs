using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>A column as it was and as it is to be.</summary>
internal sealed record ColumnPair(PhysicalColumn Before, PhysicalColumn After)
{
    private bool IsRetyped =>
        Before.Definition.DslType != After.Definition.DslType
        || Before.Definition.ColumnType != After.Definition.ColumnType;

    /// <summary>
    /// The columns that a table keeps, paired by the members that they are. One that the database computes (116) is among
    /// them while it computes the same of columns of the same types: no database changes what it is, and it is made again.
    /// </summary>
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

        return [.. pairs.Where(x => !x.IsComputedAnew(pairs))];

        static IReadOnlyList<(int Entity, string? Member)> NamesOf(PhysicalColumn column) =>
            [.. column.Path.Select(x => (x.Entity, Member: (string?)x.Member))];

        static bool IsPartAndValue(PhysicalColumn part, PhysicalColumn value) =>
            part.Path.Count > 0 && value.Part.Length == 0;

        static bool IsOneTheStartOfTheOther(
            IReadOnlyList<(int Entity, string? Member)> one,
            IReadOnlyList<(int Entity, string? Member)> other
        )
        {
            var shared = Math.Min(one.Count, other.Count);

            return shared > 0
                && one.Count != other.Count
                && one.Take(shared).SequenceEqual(other.Take(shared));
        }

        // The column of the member that held the same part of the key. A part is the members it is read through, under the
        // names they had then; without them, as for a kept column, it is the column of the same name.
        PhysicalColumn? Counterpart(string member, PhysicalColumn column)
        {
            var columns = before.Columns.Where(x => x.Member == member).ToList();

            if (IsConvertedWhole(columns, column))
            {
                return columns[0];
            }

            if (column.Part.Length == 0)
            {
                return columns.FirstOrDefault(x => x.Part.Length == 0);
            }

            if (column.Path.Count == 0 || columns.Any(x => x.Path.Count == 0))
            {
                return columns.FirstOrDefault(x => x.Definition.Name == column.Definition.Name);
            }

            var path = column.Path.Select(x => (x.Entity, Member: origins.Before(x))).ToList();

            return columns.FirstOrDefault(x => NamesOf(x).SequenceEqual(path))
                ?? Converted(columns, column, path);
        }

        // A value that became a relation over its one column, or the other way (086), where the key that it refers to is of
        // several columns: that of the relation holds a part of the key, and that of the value none.
        bool IsConvertedWhole(List<PhysicalColumn> columns, PhysicalColumn column) =>
            columns is [{ } was]
            && after.Columns.Count(x => x.Member == column.Member) == 1
            && (
                IsPartAndValue(was, column) && !after.References.Contains(column.Member)
                || IsPartAndValue(column, was) && !before.References.Contains(was.Member)
            );

        // The part whose value became a relation, or the other way (086): the one way goes on where the other ends. The
        // relation has one column of its own, so that a single column of each side is read through that member.
        PhysicalColumn? Converted(
            List<PhysicalColumn> columns,
            PhysicalColumn column,
            IReadOnlyList<(int Entity, string? Member)> path
        )
        {
            var candidates = columns.Where(x => IsOneTheStartOfTheOther(NamesOf(x), path)).ToList();

            if (candidates.Count != 1)
            {
                return null;
            }

            var was = NamesOf(candidates[0]);

            var alike = after.Columns.Count(x =>
                x.Member == column.Member
                && IsOneTheStartOfTheOther(
                    was,
                    [.. x.Path.Select(y => (y.Entity, Member: origins.Before(y)))]
                )
            );

            return alike == 1 ? candidates[0] : null;
        }
    }

    private bool IsComputedAnew(IReadOnlyList<ColumnPair> pairs)
    {
        var (before, after) = (Before.Definition, After.Definition);

        if (before.Kept is not { } was || after.Kept is not { } now)
        {
            return before.Kept is not null || after.Kept is not null;
        }

        var readAs = was.WithColumns(x =>
            pairs.FirstOrDefault(y => y.Before.Definition.Name == x)?.After.Definition.Name ?? x
        );

        return IsRetyped
            || before.NotNull != after.NotNull
            || !IndexedExpression.IsSame(readAs.Sql, now.Sql)
            || pairs.Any(x => x.IsRetyped && was.Columns.Contains(x.Before.Definition.Name));
    }
}
