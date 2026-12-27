using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Ir;

/// <summary>What a check constraint holds a row to; each dialect writes its own text of it.</summary>
internal abstract record CheckCondition;

/// <summary>The expression of a <c>@check</c>.</summary>
internal sealed record ExpressionCondition(SqlExpr Expression) : CheckCondition;

/// <summary>The SQL of a <c>@check</c> with <c>language: "sql"</c> (061), written as it is.</summary>
internal sealed record SqlCondition(Parsing.CheckSql Sql) : CheckCondition;

/// <summary>The bounds of <c>@min</c>, <c>@max</c>, <c>@minx</c>, <c>@maxx</c> or <c>@range</c>.</summary>
internal sealed record BoundCondition(ColumnExpr Column, EquatableArray<Bound> Bounds)
    : CheckCondition;

/// <summary>One side that a column is held to.</summary>
/// <param name="Operator">How the column compares with the literal.</param>
/// <param name="Literal">The bound as written in the schema, not SQL.</param>
internal sealed record Bound(ComparisonOperator Operator, string Literal);

/// <summary>The values of <c>@one_of</c>, as written in the schema.</summary>
internal sealed record OneOfCondition(ColumnExpr Column, EquatableArray<ConstraintArg> Values)
    : CheckCondition;

/// <summary>The length of <c>@length</c>, <c>@min_length</c> or <c>@max_length</c>.</summary>
internal sealed record LengthCondition(
    ColumnExpr Column,
    ComparisonOperator Operator,
    string Length
) : CheckCondition;

/// <summary>Columns that are all NULL or none of them: an optional reference of several columns (040).</summary>
internal sealed record AllOrNoneCondition(EquatableArray<ColumnExpr> Columns) : CheckCondition;

/// <summary>The pattern of <c>@regex</c>.</summary>
internal sealed record PatternCondition(string Pattern) : CheckCondition
{
    /// <summary>The type that <c>@postgres::column_type</c> gave the column (044).</summary>
    public Schema.DatabaseColumnType? ColumnType { get; init; }
}
