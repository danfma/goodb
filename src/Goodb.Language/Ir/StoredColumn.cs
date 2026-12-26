using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// The column whose value an expression reads as it is stored, and so has the type of (044): the column itself, what a
/// subquery, <c>Min</c>, <c>Max</c>, a fallback or a choice takes from one. What is computed from a column has no such
/// type.
/// </summary>
/// <param name="ColumnType">The type that <c>@postgres::column_type</c> gave the column, or null.</param>
/// <param name="ValueType">The GoodbQL type of its value.</param>
/// <param name="IsKey">Whether it is the key of its table.</param>
internal sealed record StoredColumn(DatabaseColumnType? ColumnType, GoodbType ValueType, bool IsKey)
{
    public static StoredColumn? Of(SqlExpr expression) =>
        expression switch
        {
            ColumnExpr x => new StoredColumn(x.ColumnType, x.Type, x.IsKey),
            GroupExpr x => Of(x.Inner),
            GuardedExpr x => Of(x.Value),
            ScalarExpr { Block.Items: [ExpressionItem item, ..] } => Of(item.Expr),
            AggregateExpr
            {
                Function: AggregateFunction.Min or AggregateFunction.Max,
                Value: { } value,
            } => Of(value) is { } column ? column with { IsKey = false } : null,
            CoalesceExpr x => FirstTyped(Of(x.Value), Of(x.Fallback)),
            CaseExpr x => FirstTyped(Of(x.Then), Of(x.Otherwise)),
            _ => null,
        };

    private static StoredColumn? FirstTyped(StoredColumn? one, StoredColumn? other) =>
        one?.ColumnType is not null ? one
        : other?.ColumnType is not null ? other
        : one ?? other;
}
