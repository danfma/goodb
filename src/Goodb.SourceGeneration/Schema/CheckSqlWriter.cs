using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Writes a check as the text that has been in databases and migrations since 012: one space between every token,
/// authored parentheses kept, and the sign of a number apart. Changing it would change the definition of an
/// unchanged schema (016 SC-004).
/// </summary>
internal static class CheckSqlWriter
{
    public static string Write(SqlExpr expression) =>
        expression switch
        {
            ColumnExpr x => "\"" + x.Column + "\"",
            LiteralExpr x => Literal(x),
            InstantExpr x => InstantLiteral.Sql(x.UtcTicks),
            WallClockExpr x => LocalDateTimeLiteral.Sql(x.Ticks),
            DateExpr x => DateLiteral.Sql(x.Date),
            TimeExpr x => TimeLiteral.Sql(x.Ticks),
            GroupExpr x => "( " + Write(x.Inner) + " )",
            ComparedWholeExpr x => AsNumber(Write(x.Operand), x.To),
            NotExpr x => "NOT " + Write(x.Operand),
            LogicalExpr x => Write(x.Left)
                + (x.Operator == LogicalOperator.And ? " AND " : " OR ")
                + Write(x.Right),
            ComparisonExpr x => Write(x.Left)
                + " "
                + SqlOperator.Of(x.Operator)
                + " "
                + Write(x.Right),
            IsNullExpr x => Write(x.Operand) + (x.Negated ? " IS NOT NULL" : " IS NULL"),
            InExpr { Items.Count: 0 } x => x.Negated ? "TRUE" : "FALSE",
            InExpr x => Write(x.Operand)
                + (x.Negated ? " NOT IN ( " : " IN ( ")
                + string.Join(" , ", x.Items.Select(Write))
                + " )",
            _ => throw new System.NotSupportedException(
                $"A check cannot hold {expression.GetType().Name}."
            ),
        };

    /// <summary>
    /// A whole number compared as <paramref name="type"/>. The text is what PostgreSQL needs; SQLite reads
    /// <c>double precision</c> the same way, and its renderers rewrite the other two forms.
    /// </summary>
    public static string AsNumber(string sql, GoodbType type) =>
        "CAST("
        + sql
        + type.Name switch
        {
            "Decimal" => " AS numeric)",
            "Float" => " AS real)",
            "Double" => " AS double precision)",
            _ => throw new System.NotSupportedException($"A check cannot compare as {type}."),
        };

    private static string Literal(LiteralExpr literal) =>
        literal.Kind switch
        {
            LiteralKind.Text => "'" + literal.Text.Replace("'", "''") + "'",
            LiteralKind.Boolean => literal.Text.ToUpperInvariant(),
            _ => literal.Text.StartsWith("-", System.StringComparison.Ordinal)
                ? "- " + literal.Text.Substring(1)
                : literal.Text,
        };
}
