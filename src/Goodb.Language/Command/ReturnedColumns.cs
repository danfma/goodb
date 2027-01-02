using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The columns that a statement returns for the plan of a <c>select</c>. The select list of that asks for a column as often
/// as it is read, and has the shared part of an optional reference under a condition. Here each column is asked for once,
/// and C# looks at those that say whether the reference is there. A computed value (127) is asked for where it stands, as it
/// may be another each time.
/// </summary>
internal sealed class ReturnedColumns(ShapePlan plan)
{
    private readonly List<SqlExpr> _columns = [];
    private readonly Dictionary<int, int> _computed = [];

    private readonly List<SqlExpr> _selected =
    [
        .. plan.Items.Cast<ExpressionItem>().Select(x => x.Expr),
    ];

    /// <summary>The columns and the computed values that were placed so far, in the order of the statement.</summary>
    public IReadOnlyList<SqlExpr> All => _columns;

    /// <summary>The value, read from where its columns are in the statement.</summary>
    public ResultValue Place(ResultValue value) =>
        value switch
        {
            RowRead x => PlaceRead(x),
            RowIsNull x => new RowIsNull(PlaceOf(x.Ordinal)),
            PresentValue x => x with { IsAbsent = Place(x.IsAbsent), Value = Place(x.Value) },
            Construction x => x with
            {
                Arguments = [.. x.Arguments.Select(y => y with { Value = Place(y.Value) })],
            },
            _ => throw new NotSupportedException($"Not a value of the row: {value}"),
        };

    // A read that cannot be null is inside a key whose presence was asked already.
    private ResultValue PlaceRead(RowRead read)
    {
        var placed = (ResultValue)(read with { Ordinal = PlaceOf(read.Ordinal) });

        if (
            !read.CanBeNull
            || _selected[read.Ordinal] is not GuardedExpr { Value: ColumnExpr } guarded
        )
        {
            return placed;
        }

        return guarded.Guards.Aggregate(
            placed,
            (value, guard) => new PresentValue(new RowIsNull(PlaceOf((ColumnExpr)guard)), value)
        );
    }

    private int PlaceOf(int selected)
    {
        if (ColumnOf(_selected[selected]) is { } column)
        {
            return PlaceOf(column);
        }

        if (_computed.TryGetValue(selected, out var known))
        {
            return known;
        }

        var place = Add(_selected[selected]);
        _computed.Add(selected, place);

        return place;
    }

    private int PlaceOf(ColumnExpr column)
    {
        var place = _columns.FindIndex(x => x is ColumnExpr y && y.Column == column.Column);

        return place >= 0 ? place : Add(column);
    }

    private int Add(SqlExpr value)
    {
        _columns.Add(value);

        return _columns.Count - 1;
    }

    // The column of the row that a value is, whether or not it is read only with its owner; null for a computed one.
    private static ColumnExpr? ColumnOf(SqlExpr value) =>
        value switch
        {
            ColumnExpr x => x,
            GuardedExpr { Value: ColumnExpr x } => x,
            _ => null,
        };
}
