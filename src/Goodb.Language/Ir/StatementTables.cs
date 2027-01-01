using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir;

/// <summary>Collects every table referenced anywhere in a <see cref="SqlStatement"/> IR tree (082).</summary>
internal static class StatementTables
{
    public static IReadOnlyCollection<TableRef> Of(SqlStatement statement)
    {
        var tables = new HashSet<TableRef>();
        VisitStatement(statement, tables);

        return tables;
    }

    private static void VisitStatement(SqlStatement statement, HashSet<TableRef> tables)
    {
        switch (statement)
        {
            case InsertStatement insert:
                tables.Add(insert.Table);

                foreach (var value in insert.Values)
                {
                    VisitValue(value, tables);
                }

                if (insert.OnConflict?.Update is { } conflictUpdate)
                {
                    foreach (var assignment in conflictUpdate.Assignments)
                    {
                        VisitValue(assignment.Value, tables);
                    }

                    if (conflictUpdate.Condition is { } condition)
                    {
                        VisitExpr(condition, tables);
                    }
                }

                break;

            case UpdateStatement update:
                tables.Add(update.Table);

                foreach (var assignment in update.Assignments)
                {
                    VisitValue(assignment.Value, tables);
                }

                foreach (var condition in update.Where)
                {
                    VisitExpr(condition, tables);
                }

                if (update.Selection is { } selection)
                {
                    foreach (var join in selection.OrderJoins)
                    {
                        VisitJoin(join, tables);
                    }

                    foreach (var term in selection.OrderBy)
                    {
                        VisitExpr(term.Expr, tables);
                    }
                }

                break;

            case DeleteStatement delete:
                tables.Add(delete.Table);

                foreach (var condition in delete.Where)
                {
                    VisitExpr(condition, tables);
                }

                break;

            case RefreshStatement refresh:
                tables.Add(refresh.View);
                break;

            case CallStatement call:
                VisitExpr(call.Call, tables);
                break;

            case SelectBlock block:
                VisitBlock(block, tables);
                break;

            default:
                throw new NotSupportedException(
                    $"Unsupported statement for table collection: {statement.GetType().Name}"
                );
        }
    }

    private static void VisitBlock(SelectBlock block, HashSet<TableRef> tables)
    {
        foreach (var held in block.Held)
        {
            VisitBlock(held.Block, tables);
        }

        VisitSource(block.From, tables);

        foreach (var join in block.Joins)
        {
            VisitJoin(join, tables);
        }

        foreach (var condition in block.Where)
        {
            VisitExpr(condition, tables);
        }

        foreach (var group in block.GroupBy)
        {
            VisitExpr(group.Expr, tables);
        }

        foreach (var condition in block.Having)
        {
            VisitExpr(condition, tables);
        }

        foreach (var item in block.Items)
        {
            switch (item)
            {
                case ExpressionItem expr:
                    VisitExpr(expr.Expr, tables);
                    break;
                case CollectionItem collection:
                    VisitBlock(collection.Rows, tables);
                    break;
                default:
                    throw new NotSupportedException(
                        $"Unsupported select item for table collection: {item.GetType().Name}"
                    );
            }
        }

        foreach (var term in block.OrderBy)
        {
            VisitExpr(term.Expr, tables);
        }
    }

    private static void VisitSource(RowSource source, HashSet<TableRef> tables)
    {
        switch (source)
        {
            case TableSource table:
                tables.Add(table.Table);
                break;
            case BlockSource block:
                VisitBlock(block.Block, tables);
                break;
            case CombinedSource combined:
                foreach (var part in combined.Blocks)
                {
                    VisitBlock(part, tables);
                }

                break;
            // What is held is visited with the statement that holds it.
            case SingleRowSource or HeldSource or PackedSource:
                break;
            default:
                throw new NotSupportedException(
                    $"Unsupported row source for table collection: {source.GetType().Name}"
                );
        }
    }

    private static void VisitJoin(SqlJoinClause join, HashSet<TableRef> tables)
    {
        switch (join)
        {
            case SqlJoin sqlJoin:
                VisitSource(sqlJoin.Target, tables);
                VisitExpr(sqlJoin.On, tables);
                break;

            case ComputeJoin compute:
                VisitExpr(compute.Value, tables);

                foreach (var after in compute.After)
                {
                    VisitExpr(after, tables);
                }

                break;

            default:
                throw new NotSupportedException(
                    $"Unsupported join clause for table collection: {join.GetType().Name}"
                );
        }
    }

    private static void VisitValue(SqlValue value, HashSet<TableRef> tables)
    {
        switch (value)
        {
            case ComputedValue computed:
                VisitExpr(computed.Expr, tables);
                break;

            case NextPositionValue next:
                tables.Add(next.Table);
                VisitExpr(next.OfOwner, tables);

                if (next.PartitionedBy is { } partitioned)
                {
                    foreach (var expr in partitioned)
                    {
                        VisitExpr(expr, tables);
                    }
                }

                break;

            case SharedPartValue shared:
                VisitValue(shared.Value, tables);

                foreach (var test in shared.Tests)
                {
                    VisitExpr(test.Claimed, tables);
                    VisitExpr(test.Held, tables);
                }

                break;

            case ParamValue
            or FilledValue:
                break;

            default:
                throw new NotSupportedException(
                    $"Unsupported value for table collection: {value.GetType().Name}"
                );
        }
    }

    private static void VisitExpr(SqlExpr expr, HashSet<TableRef> tables)
    {
        switch (expr)
        {
            case ComparisonExpr c:
                VisitExpr(c.Left, tables);
                VisitExpr(c.Right, tables);
                break;

            case RowComparisonExpr r:
                foreach (var pair in r.Pairs)
                {
                    VisitExpr(pair.Left, tables);
                    VisitExpr(pair.Right, tables);
                }

                break;

            case ComparedWholeExpr c:
                VisitExpr(c.Operand, tables);
                break;

            case LogicalExpr l:
                VisitExpr(l.Left, tables);
                VisitExpr(l.Right, tables);
                break;

            case NotExpr n:
                VisitExpr(n.Operand, tables);
                break;

            case ConditionalExpr c:
                VisitExpr(c.Condition, tables);
                break;

            case AnyOfExpr x:
                foreach (var condition in x.Conditions)
                {
                    VisitExpr(condition, tables);
                }

                break;

            case InExpr x:
                VisitExpr(x.Operand, tables);

                foreach (var item in x.Items)
                {
                    VisitExpr(item, tables);
                }

                break;

            case InListExpr x:
                VisitExpr(x.Operand, tables);
                break;

            case ExistsExpr x:
                foreach (var join in x.Joins)
                {
                    VisitJoin(join, tables);
                }

                foreach (var condition in x.Conditions)
                {
                    VisitExpr(condition, tables);
                }

                break;

            case GroupExpr g:
                VisitExpr(g.Inner, tables);
                break;

            case IsNullExpr n:
                VisitExpr(n.Operand, tables);
                break;

            case SameKeyValueExpr s:
                VisitExpr(s.Column, tables);
                VisitExpr(s.Value, tables);
                break;

            case ArithmeticExpr a:
                VisitExpr(a.Left, tables);
                VisitExpr(a.Right, tables);
                break;

            case NegateExpr n:
                VisitExpr(n.Operand, tables);
                break;

            case BitExpr b:
                VisitExpr(b.Left, tables);
                VisitExpr(b.Right, tables);
                break;

            case ComplementExpr c:
                VisitExpr(c.Operand, tables);
                break;

            case CastExpr c:
                VisitExpr(c.Operand, tables);
                break;

            case TextCastExpr c:
                VisitExpr(c.Operand, tables);
                break;

            case CollectionTextExpr c:
                VisitExpr(c.Operand, tables);
                break;

            case MapItemExpr c:
                VisitExpr(c.Map, tables);
                VisitExpr(c.Key, tables);
                break;

            case JsonValueExpr c:
                VisitExpr(c.Document, tables);
                break;

            case KeyTextExpr c:
                VisitExpr(c.Value, tables);
                break;

            case CollectionQuestionExpr c:
                VisitExpr(c.Column, tables);

                if (c.Sought is not null)
                {
                    VisitExpr(c.Sought, tables);
                }

                break;

            case CollectionChangeExpr c:
                VisitExpr(c.Column, tables);
                VisitExpr(c.Operand, tables);

                if (c.Value is not null)
                {
                    VisitExpr(c.Value, tables);
                }

                break;

            case FitExpr f:
                VisitExpr(f.Operand, tables);
                break;

            case ByteRangeExpr b:
                VisitExpr(b.Operand, tables);
                break;

            case ConcatExpr c:
                VisitExpr(c.Left, tables);
                VisitExpr(c.Right, tables);
                break;

            case TextFunctionExpr t:
                VisitExpr(t.Text, tables);

                if (t.Argument is not null)
                {
                    VisitExpr(t.Argument, tables);
                }

                break;

            case MomentPartExpr m:
                VisitExpr(m.Moment, tables);
                break;

            case InZoneExpr z:
                VisitExpr(z.Instant, tables);
                VisitExpr(z.Zone, tables);
                break;

            case InstantOfPlaceExpr i:
                VisitExpr(i.Day, tables);
                VisitExpr(i.Time, tables);
                VisitExpr(i.Zone, tables);
                break;

            case UtcMidnightExpr m:
                VisitExpr(m.Day, tables);
                break;

            case LikeExpr l:
                VisitExpr(l.Text, tables);
                break;

            case CaseExpr c:
                VisitExpr(c.Condition, tables);
                VisitExpr(c.Then, tables);
                VisitExpr(c.Otherwise, tables);
                break;

            case CoalesceExpr c:
                VisitExpr(c.Value, tables);
                VisitExpr(c.Fallback, tables);
                break;

            case DatabaseCallExpr c:
                foreach (var arg in c.Arguments)
                {
                    VisitExpr(arg, tables);
                }

                break;

            case GuardedExpr g:
                foreach (var guard in g.Guards)
                {
                    VisitExpr(guard, tables);
                }

                VisitExpr(g.Value, tables);
                break;

            case ScalarExpr s:
                VisitBlock(s.Block, tables);
                break;

            case ExistsBlockExpr e:
                VisitBlock(e.Block, tables);
                break;

            case AggregateExpr a:
                if (a.Value is not null)
                {
                    VisitExpr(a.Value, tables);
                }

                if (a.Filter is not null)
                {
                    VisitExpr(a.Filter, tables);
                }

                foreach (var part in a.DistinctParts)
                {
                    VisitExpr(part.Expr, tables);
                }

                break;

            case CheckConditionExpr c:
                VisitCondition(c.Condition, tables);
                break;

            case NotTrueExpr n:
                VisitExpr(n.Condition, tables);
                break;

            case RowNumberExpr r:
                foreach (var term in r.OrderBy)
                {
                    VisitExpr(term.Expr, tables);
                }

                foreach (var key in r.PartitionBy)
                {
                    VisitExpr(key.Expr, tables);
                }

                break;

            case WithinFirstExpr w:
                VisitExpr(w.Place, tables);
                break;

            case NextPositionExpr n:
                VisitValue(n.Next, tables);
                break;

            case OwnerRowExpr o:
                tables.Add(o.Owner);
                tables.Add(o.Items);
                break;

            case ColumnExpr
            or HeldValueExpr
            or PackedRowsExpr
            or ReadsRowExpr
            or RowValueExpr
            or ParamExpr
            or LiteralExpr
            or WrittenValueExpr
            or NullExpr
            or InstantExpr
            or WallClockExpr
            or NowExpr
            or SessionExpr
            or OneExpr
            or DateExpr
            or TimeExpr
            or FilledExpr:
                break;

            default:
                throw new NotSupportedException(
                    $"Unsupported expression for table collection: {expr.GetType().Name}"
                );
        }
    }

    private static void VisitCondition(CheckCondition condition, HashSet<TableRef> tables)
    {
        switch (condition)
        {
            case ExpressionCondition expression:
                VisitExpr(expression.Expression, tables);
                break;

            case SqlCondition
            or BoundCondition
            or OneOfCondition
            or LengthCondition
            or AllOrNoneCondition
            or PatternCondition:
                break;

            default:
                throw new NotSupportedException(
                    $"Unsupported check condition for table collection: {condition.GetType().Name}"
                );
        }
    }
}
