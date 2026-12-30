using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// Makes a block the source of another one (026). What the outer one reads of a source that only the inner one has
/// is read from a column the inner one exports for it. A column of the row the blocks are about keeps its name, so
/// that the outer one reads it as it did.
/// </summary>
internal static class BlockSealer
{
    /// <summary>The aliases whose columns a block can read without them being around it.</summary>
    public static IEnumerable<string> Defines(SelectBlock block)
    {
        var from = block.From switch
        {
            BlockSource source => Defines(source.Block),
            { Alias: { } alias } => [alias],
            _ => [],
        };

        return from.Concat(block.Joins.Select(Alias));
    }

    /// <summary>Returns <paramref name="outer"/> reading its rows from <paramref name="inner"/>.</summary>
    /// <param name="inner">The block that becomes the source.</param>
    /// <param name="outer">The block around it; its own source is replaced.</param>
    /// <param name="name">The name of the rows, which is the alias of the row in both.</param>
    /// <param name="isMaterialized">Whether the rows are computed once.</param>
    /// <param name="writesComputed">
    /// Whether the source is the step that computes the values it is asked for, instead of a block that has them
    /// among its joins, which computes each once.
    /// </param>
    public static SelectBlock Seal(
        SelectBlock inner,
        SelectBlock outer,
        string name,
        bool isMaterialized = false,
        bool writesComputed = false
    )
    {
        var source = inner;
        var inside = new HashSet<string>(Defines(inner));
        var outside = new HashSet<string>(outer.Joins.Select(Alias));

        var rewriter = new SqlRewriter(column =>
        {
            var alias = column.Alias!;

            if (outside.Contains(alias) || (alias != name && !inside.Contains(alias)))
            {
                return column;
            }

            var (exported, exportedAs) = Export(source, column, name, writesComputed);
            source = exported;

            return column with
            {
                Alias = name,
                Column = exportedAs,
            };
        });

        var sealedOuter = outer with
        {
            Items = [.. outer.Items.Select(rewriter.Rewrite)],
            Joins = [.. outer.Joins.Select(rewriter.Rewrite)],
            Where = [.. outer.Where.Select(rewriter.Rewrite)],
            GroupBy = [.. outer.GroupBy.Select(rewriter.Rewrite)],
            Having = [.. outer.Having.Select(rewriter.Rewrite)],
            OrderBy = [.. outer.OrderBy.Select(rewriter.Rewrite)],
        };

        // A statement has to select something.
        if (source.Items.Count == 0)
        {
            source = source with
            {
                Items = [new ExpressionItem(new OneExpr(GoodbType.Int), "__one")],
            };
        }

        return sealedOuter with
        {
            From = new BlockSource(source, name, isMaterialized),
        };
    }

    // The block with a column of its own for what 'column' names, and the name of that column.
    private static (SelectBlock Block, string Name) Export(
        SelectBlock block,
        ColumnExpr column,
        string root,
        bool writesComputed
    )
    {
        var alias = column.Alias!;
        var name = alias == root ? column.Column : alias + "." + column.Column;

        if (block.Items.OfType<ExpressionItem>().Any(x => OutputName(x) == name))
        {
            return (block, name);
        }

        var (read, value) = Read(block, column, root, writesComputed);

        var item = new ExpressionItem(
            value,
            value is ColumnExpr plain && plain.Column == name ? null : name
        );

        return (read with { Items = [.. read.Items, item] }, name);
    }

    // What the block itself writes to read 'column'.
    private static (SelectBlock Block, SqlExpr Value) Read(
        SelectBlock block,
        ColumnExpr column,
        string root,
        bool writesComputed
    )
    {
        var alias = column.Alias!;
        var computed = block.Joins.OfType<ComputeJoin>().FirstOrDefault(x => x.Alias == alias);

        if (writesComputed && computed is not null)
        {
            return (block, computed.Value);
        }

        if (block.Joins.Any(x => Alias(x) == alias) || block.From is not BlockSource source)
        {
            return (block, column);
        }

        var (exported, name) = Export(source.Block, column, root, writesComputed);

        return (
            block with
            {
                From = source with { Block = exported },
            },
            column with
            {
                Alias = root,
                Column = name,
            }
        );
    }

    private static string? OutputName(ExpressionItem item) =>
        item.Alias ?? (item.Expr as ColumnExpr)?.Column;

    private static string Alias(SqlJoinClause join) =>
        join switch
        {
            SqlJoin x => x.Target.Alias!,
            ComputeJoin x => x.Alias,
            _ => throw new System.NotSupportedException($"Unknown join: {join.GetType().Name}"),
        };
}
