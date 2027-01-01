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
    /// Whether grouped <paramref name="block"/> requires sealing for <paramref name="wrapsInSubquery"/> (or for
    /// selected collections when <paramref name="sealCollections"/> is true).
    /// </summary>
    public static bool NeedsSeal(
        SelectBlock block,
        bool sealCollections,
        Func<SqlExpr, bool> wrapsInSubquery
    )
    {
        if (block.GroupBy.Count == 0)
        {
            return false;
        }

        if (sealCollections && block.Items.OfType<CollectionItem>().Any() && !block.Distinct)
        {
            return true;
        }

        if (block.GroupAlias is not { } groupAlias)
        {
            return false;
        }

        return block
                .Items.OfType<ExpressionItem>()
                .Any(x => SqlInspect.HasWrappedGroupAggregate(x.Expr, groupAlias, wrapsInSubquery))
            || block.Having.Any(x =>
                SqlInspect.HasWrappedGroupAggregate(x, groupAlias, wrapsInSubquery)
            )
            || block.OrderBy.Any(x =>
                SqlInspect.HasWrappedGroupAggregate(x.Expr, groupAlias, wrapsInSubquery)
            );
    }

    /// <summary>
    /// Seals a grouped query stage during IR assembly for dialect-neutral subqueries and nested collections.
    /// </summary>
    public static SelectBlock SealStage(
        SelectBlock block,
        string alias,
        SelectBlock? preceding,
        out List<SqlOrderExpr> carriedOrder
    ) =>
        Seal(
            block,
            alias,
            preceding,
            SqlInspect.IsSubqueryNode,
            keepInnerGroupAlias: true,
            out carriedOrder
        );

    /// <summary>
    /// Lowers a grouped <see cref="SelectBlock"/> when any expression places a group aggregate inside a node matched
    /// by <paramref name="wrapsInSubquery"/>.
    /// </summary>
    public static SelectBlock SealForDialect(SelectBlock block, Func<SqlExpr, bool> wrapsInSubquery)
    {
        if (
            SourceAlias(block.From) is not { } alias
            || !NeedsSeal(block, sealCollections: false, wrapsInSubquery)
        )
        {
            return block;
        }

        return Seal(
            block,
            alias,
            preceding: null,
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
        SelectBlock block,
        string alias,
        SelectBlock? preceding,
        Func<SqlExpr, bool> wrapsInSubquery,
        bool keepInnerGroupAlias,
        out List<SqlOrderExpr> carriedOrder
    )
    {
        var groupAlias = block.GroupAlias;

        var (innerItems, outerItems) = PartitionItems(
            block.Items,
            alias,
            groupAlias,
            wrapsInSubquery
        );

        var unguardedHoister = CreateAggregateHoister(
            groupAlias,
            alias,
            guards: default,
            innerItems
        );

        HoistItems(outerItems, unguardedHoister, groupAlias, wrapsInSubquery);

        var (innerHaving, outerWhere) = PartitionHaving(
            block.Having,
            innerItems,
            alias,
            groupAlias,
            wrapsInSubquery
        );

        var hasOuterOrder =
            groupAlias is not null
            && block.OrderBy.Any(x =>
                SqlInspect.HasWrappedGroupAggregate(x.Expr, groupAlias, wrapsInSubquery)
            );

        // DISTINCT, outer post-aggregate WHERE, and hoisted outer ORDER BY must run before LIMIT/OFFSET.
        var pageOnOuter = block.Distinct || outerWhere.Count > 0 || hasOuterOrder;

        carriedOrder = BuildCarriedOrder(
            block.OrderBy,
            innerItems,
            alias,
            unguardedHoister,
            groupAlias,
            wrapsInSubquery
        );

        var grouped = block with
        {
            Items = [.. innerItems],
            GroupAlias = keepInnerGroupAlias ? groupAlias : null,
            Having = [.. innerHaving],
            OrderBy = pageOnOuter ? [] : block.OrderBy,
            Take = pageOnOuter ? null : block.Take,
            Skip = pageOnOuter ? null : block.Skip,
            Distinct = false,
            IsOrderTotal = false,
        };

        var source = preceding is null ? grouped : BlockSealer.Seal(preceding, grouped, alias);

        if (
            pageOnOuter
            && (block.Take is not null || block.Skip is not null)
            && !block.Distinct
            && outerItems.OfType<CollectionItem>().Any()
        )
        {
            return SealOuterPageWithCollections(
                source,
                block,
                alias,
                outerItems,
                outerWhere,
                carriedOrder
            );
        }

        var outer = new SelectBlock(block.From, [.. outerItems])
        {
            Where = [.. outerWhere],
            OrderBy = [.. carriedOrder],
            Take = pageOnOuter ? block.Take : null,
            Skip = pageOnOuter ? block.Skip : null,
            Distinct = block.Distinct,
        };

        return BlockSealer.Seal(source, outer, alias);
    }

    // When paging moves to the outer layer and collections are selected, seal the page before collections so
    // lateral/correlated child queries evaluate only for rows inside the page.
    private static SelectBlock SealOuterPageWithCollections(
        SelectBlock source,
        SelectBlock block,
        string alias,
        List<SqlSelectItem> outerItems,
        List<SqlExpr> outerWhere,
        List<SqlOrderExpr> carriedOrder
    )
    {
        var page = new SelectBlock(block.From, [])
        {
            Where = [.. outerWhere],
            OrderBy = [.. carriedOrder],
            Take = block.Take,
            Skip = block.Skip,
        };

        var outerWithChildren = new SelectBlock(block.From, [.. outerItems])
        {
            OrderBy = [.. carriedOrder],
        };

        return BlockSealer.Seal(BlockSealer.Seal(source, page, alias), outerWithChildren, alias);
    }

    private static (List<ExpressionItem> InnerItems, List<SqlSelectItem> OuterItems) PartitionItems(
        EquatableArray<SqlSelectItem> items,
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
                // Always use a synthetic inner alias so a user projection name (e.g. 'status = count(g)') never
                // shadows a grouped root column exported later by BlockSealer.
                var innerName = $"__gs{i}";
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
        EquatableArray<SqlExpr> having,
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

            outerWhere.Add(
                condition is AnyOfExpr any
                    ? new AnyOfExpr([.. any.Conditions.Select(Hoisted)])
                    : Hoisted(condition)
            );
        }

        return (innerHaving, outerWhere);

        // Preserve 'when' guards on hoisted aggregates so omitted optional parameters emit NULL with no bind.
        SqlExpr Hoisted(SqlExpr condition) =>
            condition is ConditionalExpr conditional
                ? conditional with
                {
                    Condition = CreateAggregateHoister(
                            groupAlias!,
                            alias,
                            conditional.Guards,
                            innerItems
                        )
                        .Rewrite(conditional.Condition),
                }
                : CreateAggregateHoister(groupAlias!, alias, guards: default, innerItems)
                    .Rewrite(condition);
    }

    private static List<SqlOrderExpr> BuildCarriedOrder(
        EquatableArray<SqlOrderExpr> order,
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
            CombinedSource combined => combined.Name,
            HeldSource held => held.Name,
            PackedSource packed => packed.Name,
            _ => null,
        };
}
