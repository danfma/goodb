using System;
using System.Linq;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// Has the value of an average that runs a query or calls a function of the database computed once for each row, where the
/// database writes that value in a sum and in a count (#384): it would run for each.
/// </summary>
internal static class AveragedValue
{
    private const string Rows = "__averaged";
    private const string Column = "__v";

    /// <summary>
    /// The block with the values selected first; the same one where nothing would run again, and for an average of a group,
    /// which has a filter of its own.
    /// </summary>
    /// <param name="block">A block, which selects nothing but the average where it has such a value.</param>
    /// <param name="isWrittenTwice">Whether the database writes the value of an average twice.</param>
    public static SelectBlock SelectFirst(
        SelectBlock block,
        Func<AggregateExpr, bool> isWrittenTwice
    )
    {
        if (
            block.Items.Count != 1
            || block.Items[0]
                is not ExpressionItem
                {
                    Expr: AggregateExpr
                    {
                        Function: AggregateFunction.Average,
                        GroupAlias: null
                    } average
                } item
            || average.Value is not { } value
            || !isWrittenTwice(average)
        )
        {
            return block;
        }

        if (value is ColumnExpr column)
        {
            return
                block.From is BlockSource { IsReadByAggregateAlone: true } rows
                && IsCopiedFrom(rows.Block, column)
                ? block with
                {
                    From = rows with { IsMaterialized = true },
                }
                : block;
        }

        return SqlInspect.RunsAgain(value) ? OverRows(block, item, average, value) : block;
    }

    // Rows of their own, and no subquery beside each row: PostgreSQL may keep what such a one gave for an equal value.
    private static SelectBlock OverRows(
        SelectBlock block,
        ExpressionItem item,
        AggregateExpr average,
        SqlExpr value
    )
    {
        var values = new SelectBlock(block.From, [new ExpressionItem(value, Column)])
        {
            Joins = block.Joins,
            Where = block.Where,
        };

        var read = new ColumnExpr(Rows, Column, StoredColumn.TypeOf(value, average.ValueType));

        return block with
        {
            From = new BlockSource(values, Rows, IsMaterialized: true),
            Items = [item with { Expr = average with { Value = read } }],
            Joins = [],
            Where = [],
        };
    }

    // Databases pull such rows up, and put what a column is made of in each place that reads it.
    private static bool IsCopiedFrom(SelectBlock rows, ColumnExpr column) =>
        rows is { Distinct: false, Take: null, Skip: null, GroupBy.Count: 0 }
        && rows.Items.OfType<ExpressionItem>()
            .Any(x => x.Alias == column.Column && SqlInspect.RunsAgain(x.Expr));
}
