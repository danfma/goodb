using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <content>
/// What a query gives back of the values of C# that it was sent (079, 112). The least and the greatest of the rows are
/// values of them as they are, so each column is followed to where it is selected or computed. What is summed is the
/// database's to round.
/// </content>
internal sealed partial class UnitScope
{
    // The blocks around the value that is looked at, the innermost last, each as far as it was limited.
    private readonly List<SelectBlock> _limitedBlocks = [];

    private SelectBlock LimitedItem(SelectBlock block, int ordinal, DecimalLimit limit)
    {
        if (block.Items[ordinal] is not ExpressionItem item)
        {
            return block;
        }

        _limitedBlocks.Add(block);
        var limited = item with { Expr = Limited(item.Expr, limit) };
        var read = _limitedBlocks[^1];
        _limitedBlocks.RemoveAt(_limitedBlocks.Count - 1);

        return read with
        {
            Items = [.. read.Items.Select((x, i) => i == ordinal ? limited : x)],
        };
    }

    private void LimitColumn(ColumnExpr column, DecimalLimit limit)
    {
        for (var depth = _limitedBlocks.Count - 1; depth >= 0; depth--)
        {
            var block = _limitedBlocks[depth];

            if (block.From.Alias == column.Alias)
            {
                var source = Around(depth, () => LimitedSource(block.From, column.Column, limit));
                _limitedBlocks[depth] = _limitedBlocks[depth] with { From = source };

                return;
            }

            var place = block
                .Joins.ToList()
                .FindIndex(x =>
                    x is ComputeJoin join
                    && join.Alias == column.Alias
                    && join.Name == column.Column
                );

            if (place < 0)
            {
                continue;
            }

            var computed = (ComputeJoin)block.Joins[place];

            // It may read what was computed before it, in the same block.
            var limited = computed with
            {
                Value = Around(depth + 1, () => Limited(computed.Value, limit)),
            };

            _limitedBlocks[depth] = _limitedBlocks[depth] with
            {
                Joins = [.. _limitedBlocks[depth].Joins.Select((x, i) => i == place ? limited : x)],
            };

            return;
        }
    }

    // Reads with the first blocks alone, which are all that is seen from there, and puts the others back.
    private T Around<T>(int count, System.Func<T> read)
    {
        var inside = _limitedBlocks.GetRange(count, _limitedBlocks.Count - count);
        _limitedBlocks.RemoveRange(count, inside.Count);
        var result = read();
        _limitedBlocks.AddRange(inside);

        return result;
    }

    private RowSource LimitedSource(RowSource source, string column, DecimalLimit limit)
    {
        switch (source)
        {
            case BlockSource { Block: var block } rows:
                var place = block
                    .Items.ToList()
                    .FindIndex(x =>
                        x is ExpressionItem item
                        && (item.Alias ?? (item.Expr as ColumnExpr)?.Column) == column
                    );

                return place < 0 ? rows : rows with { Block = LimitedItem(block, place, limit) };
            case CombinedSource rows:
                var ordinal = rows.Columns.ToList().FindIndex(x => x.Name == column);

                return ordinal < 0
                    ? rows
                    : rows with
                    {
                        Blocks = [.. rows.Blocks.Select(x => LimitedItem(x, ordinal, limit))],
                    };
            default:
                return source;
        }
    }
}
