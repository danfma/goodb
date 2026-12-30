using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// Seals a grouped <see cref="SelectBlock"/> into an inner <c>GROUP BY</c> block and an outer ungrouped block whenever
/// collections, subqueries, or dialect-specific subquery wrappers read aggregates over the group (087).
/// </summary>
internal static class GroupedBlockSealer
{
    /// <summary>
    /// Whether a grouped block requires sealing for <paramref name="wrapsInSubquery"/> across its items,
    /// <c>HAVING</c>, or <c>ORDER BY</c>.
    /// </summary>
    public static bool NeedsSeal(
        string? groupAlias,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlExpr> having,
        IReadOnlyList<SqlOrderExpr> order,
        bool distinct,
        bool sealCollections,
        Func<SqlExpr, bool> wrapsInSubquery
    )
    {
        if (sealCollections && items.OfType<CollectionItem>().Any() && !distinct)
        {
            return true;
        }

        if (groupAlias is null)
        {
            return false;
        }

        return items
                .OfType<ExpressionItem>()
                .Any(x => SqlInspect.HasWrappedGroupAggregate(x.Expr, groupAlias, wrapsInSubquery))
            || having.Any(x => SqlInspect.HasWrappedGroupAggregate(x, groupAlias, wrapsInSubquery))
            || order.Any(x =>
                SqlInspect.HasWrappedGroupAggregate(x.Expr, groupAlias, wrapsInSubquery)
            );
    }

    /// <summary>
    /// Seals a grouped query stage during IR assembly for dialect-neutral subqueries and nested collections.
    /// </summary>
    public static SelectBlock SealStage(
        RowSource from,
        string alias,
        string? groupAlias,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlJoinClause> joins,
        IReadOnlyList<SqlExpr> where,
        IReadOnlyList<SqlGroupExpr> groupBy,
        IReadOnlyList<SqlExpr> having,
        SelectBlock? preceding,
        IReadOnlyList<SqlOrderExpr> order,
        SqlLimit? take,
        SqlLimit? skip,
        bool distinct,
        SqlRowLock? rowLock,
        out List<SqlOrderExpr> carriedOrder
    ) =>
        Seal(
            from,
            alias,
            groupAlias,
            items,
            joins,
            where,
            groupBy,
            having,
            preceding,
            order,
            take,
            skip,
            distinct,
            rowLock,
            SqlInspect.IsSubqueryNode,
            keepInnerGroupAlias: true,
            out carriedOrder
        );

    /// <summary>
    /// Lowers a grouped <see cref="SelectBlock"/> for a specific dialect when any expression wraps a group aggregate in
    /// a dialect-rendered subquery (e.g. PostgreSQL <see cref="FitExpr"/> or SQLite Decimal isolation / <c>EndsWith</c>).
    /// </summary>
    public static SelectBlock SealForDialect(SelectBlock block, Func<SqlExpr, bool> wrapsInSubquery)
    {
        if (
            block.GroupBy.Count == 0
            || block.GroupAlias is not { } groupAlias
            || SourceAlias(block.From) is not { } alias
            || !NeedsSeal(
                groupAlias,
                block.Items,
                block.Having,
                block.OrderBy,
                block.Distinct,
                sealCollections: false,
                wrapsInSubquery
            )
        )
        {
            return block;
        }

        return Seal(
            block.From,
            alias,
            groupAlias,
            block.Items,
            block.Joins,
            block.Where,
            block.GroupBy,
            block.Having,
            preceding: null,
            block.OrderBy,
            block.Take,
            block.Skip,
            block.Distinct,
            block.Lock,
            wrapsInSubquery,
            keepInnerGroupAlias: false,
            out _
        );
    }

    /// <summary>
    /// Exports non-column <c>ORDER BY</c> keys of a grouped stage so later non-grouped stages preserve tie-break order
    /// without repeating aggregate functions outside <c>GROUP BY</c> (087).
    /// </summary>
    public static List<SqlOrderExpr> ExportOrderKeys(
        IReadOnlyList<SqlOrderExpr> stageKeys,
        List<ExpressionItem> exported,
        string alias
    )
    {
        var carried = new List<SqlOrderExpr>(stageKeys.Count);

        for (var i = 0; i < stageKeys.Count; i++)
        {
            var term = stageKeys[i];

            if (term.Expr is ColumnExpr)
            {
                carried.Add(term);

                continue;
            }

            var name = ExportOrderExpression(term, i, exported);

            carried.Add(
                term with
                {
                    Expr = new ColumnExpr(alias, name, StoredColumn.TypeOf(term.Expr, term.Type)),
                }
            );
        }

        return carried;
    }

    private static SelectBlock Seal(
        RowSource from,
        string alias,
        string? groupAlias,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlJoinClause> joins,
        IReadOnlyList<SqlExpr> where,
        IReadOnlyList<SqlGroupExpr> groupBy,
        IReadOnlyList<SqlExpr> having,
        SelectBlock? preceding,
        IReadOnlyList<SqlOrderExpr> order,
        SqlLimit? take,
        SqlLimit? skip,
        bool distinct,
        SqlRowLock? rowLock,
        Func<SqlExpr, bool> wrapsInSubquery,
        bool keepInnerGroupAlias,
        out List<SqlOrderExpr> carriedOrder
    )
    {
        var (innerItems, outerItems) = PartitionItems(items, alias, groupAlias, wrapsInSubquery);

        var unguardedHoister = CreateAggregateHoister(
            groupAlias,
            alias,
            guards: default,
            innerItems
        );

        HoistItems(outerItems, unguardedHoister, groupAlias, wrapsInSubquery);

        var (innerHaving, outerWhere) = PartitionHaving(
            having,
            innerItems,
            alias,
            groupAlias,
            wrapsInSubquery
        );

        var hasOuterOrder =
            groupAlias is not null
            && order.Any(x =>
                SqlInspect.HasWrappedGroupAggregate(x.Expr, groupAlias, wrapsInSubquery)
            );

        // DISTINCT, outer post-aggregate WHERE, and hoisted outer ORDER BY must run before LIMIT/OFFSET.
        var pageOnOuter = distinct || outerWhere.Count > 0 || hasOuterOrder;

        carriedOrder = BuildCarriedOrder(
            order,
            innerItems,
            alias,
            unguardedHoister,
            groupAlias,
            wrapsInSubquery
        );

        var grouped = new SelectBlock(from, [.. innerItems])
        {
            Joins = [.. joins],
            Where = [.. where],
            GroupBy = [.. groupBy],
            GroupAlias = keepInnerGroupAlias ? groupAlias : null,
            Having = [.. innerHaving],
            OrderBy = pageOnOuter ? [] : [.. order],
            Take = pageOnOuter ? null : take,
            Skip = pageOnOuter ? null : skip,
            Lock = rowLock,
        };

        var source = preceding is null ? grouped : BlockSealer.Seal(preceding, grouped, alias);

        // When paging moves to the outer layer and collections are selected, seal the page before collections so
        // lateral/correlated child queries evaluate only for rows inside the page.
        if (
            pageOnOuter
            && (take is not null || skip is not null)
            && !distinct
            && outerItems.OfType<CollectionItem>().Any()
        )
        {
            var page = new SelectBlock(from, [])
            {
                Where = [.. outerWhere],
                OrderBy = [.. carriedOrder],
                Take = take,
                Skip = skip,
            };

            var outerWithChildren = new SelectBlock(from, [.. outerItems])
            {
                OrderBy = [.. carriedOrder],
                Distinct = distinct,
            };

            return BlockSealer.Seal(
                BlockSealer.Seal(source, page, alias),
                outerWithChildren,
                alias
            );
        }

        var outer = new SelectBlock(from, [.. outerItems])
        {
            Where = [.. outerWhere],
            OrderBy = [.. carriedOrder],
            Take = pageOnOuter ? take : null,
            Skip = pageOnOuter ? skip : null,
            Distinct = distinct,
        };

        return BlockSealer.Seal(source, outer, alias);
    }

    private static (List<ExpressionItem> InnerItems, List<SqlSelectItem> OuterItems) PartitionItems(
        IReadOnlyList<SqlSelectItem> items,
        string alias,
        string? groupAlias,
        Func<SqlExpr, bool> wrapsInSubquery
    )
    {
        var innerItems = new List<ExpressionItem>();
        var outerItems = new List<SqlSelectItem>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            if (
                items[i] is ExpressionItem expr
                && expr.Expr is not ColumnExpr
                && (
                    groupAlias is null
                    || !SqlInspect.HasWrappedGroupAggregate(expr.Expr, groupAlias, wrapsInSubquery)
                )
            )
            {
                var innerName = expr.Alias ?? $"__gs{i}";
                innerItems.Add(expr with { Alias = innerName });

                var exported = new ColumnExpr(
                    alias,
                    innerName,
                    StoredColumn.TypeOf(expr.Expr, expr.ValueType ?? GoodbType.String)
                );

                outerItems.Add(
                    new ExpressionItem(exported, expr.Alias) { ValueType = expr.ValueType }
                );
            }
            else
            {
                outerItems.Add(items[i]);
            }
        }

        return (innerItems, outerItems);
    }

    private static SqlRewriter CreateAggregateHoister(
        string? groupAlias,
        string alias,
        EquatableArray<string> guards,
        List<ExpressionItem> innerItems
    ) =>
        new(
            x => x,
            replaceAggregate: aggregate =>
            {
                if (groupAlias is null || aggregate.GroupAlias != groupAlias)
                {
                    return null;
                }

                var name = ExportAggregateExpression(aggregate, guards, innerItems);

                return new ColumnExpr(alias, name, StoredColumn.TypeOf(aggregate, aggregate.Type));
            }
        );

    private static void HoistItems(
        List<SqlSelectItem> outerItems,
        SqlRewriter hoistAggregates,
        string? groupAlias,
        Func<SqlExpr, bool> wrapsInSubquery
    )
    {
        for (var i = 0; i < outerItems.Count; i++)
        {
            if (outerItems[i] is CollectionItem collection)
            {
                outerItems[i] = hoistAggregates.Rewrite(collection);
            }
            else if (
                outerItems[i] is ExpressionItem expr
                && groupAlias is not null
                && SqlInspect.HasWrappedGroupAggregate(expr.Expr, groupAlias, wrapsInSubquery)
            )
            {
                outerItems[i] = hoistAggregates.Rewrite(expr);
            }
        }
    }

    private static (List<SqlExpr> InnerHaving, List<SqlExpr> OuterWhere) PartitionHaving(
        IReadOnlyList<SqlExpr> having,
        List<ExpressionItem> innerItems,
        string alias,
        string? groupAlias,
        Func<SqlExpr, bool> wrapsInSubquery
    )
    {
        var innerHaving = new List<SqlExpr>(having.Count);
        var outerWhere = new List<SqlExpr>();

        foreach (var condition in having)
        {
            if (
                groupAlias is null
                || !SqlInspect.HasWrappedGroupAggregate(condition, groupAlias, wrapsInSubquery)
            )
            {
                innerHaving.Add(condition);

                continue;
            }

            if (condition is ConditionalExpr conditional)
            {
                // Preserve 'when' guards on hoisted aggregates so omitted optional parameters emit NULL with no bind.
                var guardedHoister = CreateAggregateHoister(
                    groupAlias,
                    alias,
                    conditional.Guards,
                    innerItems
                );

                outerWhere.Add(
                    conditional with
                    {
                        Condition = guardedHoister.Rewrite(conditional.Condition),
                    }
                );
            }
            else
            {
                var unguardedHoister = CreateAggregateHoister(
                    groupAlias,
                    alias,
                    guards: default,
                    innerItems
                );

                outerWhere.Add(unguardedHoister.Rewrite(condition));
            }
        }

        return (innerHaving, outerWhere);
    }

    private static List<SqlOrderExpr> BuildCarriedOrder(
        IReadOnlyList<SqlOrderExpr> order,
        List<ExpressionItem> innerItems,
        string alias,
        SqlRewriter hoistAggregates,
        string? groupAlias,
        Func<SqlExpr, bool> wrapsInSubquery
    )
    {
        if (groupAlias is null)
        {
            return ExportOrderKeys(order, innerItems, alias);
        }

        var carried = new List<SqlOrderExpr>(order.Count);

        for (var i = 0; i < order.Count; i++)
        {
            var term = order[i];

            if (term.Expr is ColumnExpr)
            {
                carried.Add(term);

                continue;
            }

            if (SqlInspect.HasWrappedGroupAggregate(term.Expr, groupAlias, wrapsInSubquery))
            {
                carried.Add(hoistAggregates.Rewrite(term));

                continue;
            }

            var name = ExportOrderExpression(term, i, innerItems);

            carried.Add(
                term with
                {
                    Expr = new ColumnExpr(alias, name, StoredColumn.TypeOf(term.Expr, term.Type)),
                }
            );
        }

        return carried;
    }

    private static string ExportAggregateExpression(
        AggregateExpr aggregate,
        EquatableArray<string> guards,
        List<ExpressionItem> exported
    )
    {
        var existing = exported.FirstOrDefault(x =>
            Equals(UnwrapGroup(x.Expr), aggregate)
            || (
                guards.Count > 0
                && x.Expr is ConditionalExpr cond
                && Equals(UnwrapGroup(cond.Condition), aggregate)
                && cond.Guards.SequenceEqual(guards)
            )
        );

        if (existing is { Alias: { } existingAlias })
        {
            return existingAlias;
        }

        var index = exported.Count;

        while (exported.Any(x => x.Alias == $"__ga{index}"))
        {
            index++;
        }

        var name = $"__ga{index}";

        var exportedExpr =
            guards.Count > 0 ? (SqlExpr)new ConditionalExpr(aggregate, guards) : aggregate;

        exported.Add(new ExpressionItem(exportedExpr, name) { ValueType = aggregate.Type });

        return name;
    }

    private static string ExportOrderExpression(
        SqlOrderExpr term,
        int index,
        List<ExpressionItem> exported
    )
    {
        var existing = exported.FirstOrDefault(x =>
            Equals(x.Expr, term.Expr) || (x.Expr is FitExpr fit && Equals(fit.Operand, term.Expr))
        );

        if (existing is { Alias: { } existingAlias })
        {
            return existingAlias;
        }

        var candidate = index;

        while (exported.Any(x => x.Alias == $"__go{candidate}"))
        {
            candidate++;
        }

        var name = $"__go{candidate}";
        exported.Add(new ExpressionItem(term.Expr, name) { ValueType = term.Type });

        return name;
    }

    private static SqlExpr UnwrapGroup(SqlExpr expr) =>
        expr is GroupExpr grouped ? UnwrapGroup(grouped.Inner) : expr;

    private static string? SourceAlias(RowSource source) =>
        source switch
        {
            TableSource table => table.Alias,
            BlockSource block => block.Name,
            _ => null,
        };
}
