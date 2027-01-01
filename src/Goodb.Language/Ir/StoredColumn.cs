using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// The column whose value an expression reads as it is stored, and so has the type of (044): the column itself, what a
/// subquery, <c>Min</c>, <c>Max</c>, a fallback or a choice takes from one. What is computed from a column has no such
/// type, save the result of a function of the database that declares one (062).
/// </summary>
/// <param name="ColumnType">The type that <c>@postgres::column_type</c> gave the column, or null.</param>
/// <param name="ValueType">The GoodbQL type of its value.</param>
/// <param name="Key">What it is in the key of its table.</param>
internal sealed record StoredColumn(
    DatabaseColumnType? ColumnType,
    GoodbType ValueType,
    KeyStanding Key
)
{
    public static StoredColumn? Of(SqlExpr expression) =>
        expression switch
        {
            ColumnExpr x => new StoredColumn(x.ColumnType, x.Type, x.Key),
            HeldValueExpr x => new StoredColumn(x.Stored.Column, x.Stored.Value, KeyStanding.None),
            GroupExpr x => Of(x.Inner),
            GuardedExpr x => Of(x.Value),
            ScalarExpr { Block.Items: [ExpressionItem item, ..] } => Of(item.Expr),
            AggregateExpr
            {
                Function: AggregateFunction.Min or AggregateFunction.Max,
                Value: { } value,
            } => Of(value) is { } column ? column with { Key = KeyStanding.None } : null,
            CoalesceExpr x => FirstTyped(Of(x.Value), Of(x.Fallback)),
            CaseExpr x => FirstTyped(Of(x.Then), Of(x.Otherwise)),
            // Without the annotation a result has no column type, and is compared as any value.
            DatabaseCallExpr { Function: { ResultColumnType: { } type } function } =>
                new StoredColumn(type, GoodbType.From(function.ResultType), KeyStanding.None),
            _ => null,
        };

    /// <summary>What a column that takes the value of an expression is kept as.</summary>
    public static StoredType TypeOf(SqlExpr expression, GoodbType type) =>
        new(type, Of(expression)?.ColumnType);

    private static StoredColumn? FirstTyped(StoredColumn? one, StoredColumn? other) =>
        one?.ColumnType is not null ? one
        : other?.ColumnType is not null ? other
        : one ?? other;
}
