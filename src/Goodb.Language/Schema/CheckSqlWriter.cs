using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Writes a check as the text that has been in databases and migrations since 012: one space between every token,
/// authored parentheses kept, and the sign of a number apart. Changing it would change the definition of an
/// unchanged schema (016 SC-004). The one exception is a unary <c>+</c>, which is not written.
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
            ArithmeticExpr x => Arithmetic(x.Left)
                + " "
                + ArithmeticTranslator.Symbol(x.Operator)
                + " "
                + Arithmetic(x.Right),
            NegateExpr x => "- " + Arithmetic(x.Operand),
            BitExpr x => Write(x.Left)
                + " "
                + ArithmeticTranslator.Symbol(x.Operator)
                + " "
                + Write(x.Right),
            ComplementExpr x => ArithmeticTranslator.Symbol(PrefixOperator.Complement)
                + " "
                + Arithmetic(x.Operand),
            // A wider number needs no word in a definition: each database widens as it computes.
            CastExpr x => Write(x.Operand),
            LogicalExpr x => Write(x.Left)
                + (x.Operator == LogicalOperator.And ? " AND " : " OR ")
                + Write(x.Right),
            ComparisonExpr x when ComparesLongNumbers(x.Type, [x.Left, x.Right]) => Comparison(
                x,
                AsExactNumber
            ),
            ComparisonExpr x => Comparison(x, Write),
            IsNullExpr x => Write(x.Operand) + (x.Negated ? " IS NOT NULL" : " IS NULL"),
            InExpr { Items.Count: 0 } x => x.Negated ? "TRUE" : "FALSE",
            InExpr x when ComparesLongNumbers(x.Type, [x.Operand, .. x.Items]) => Membership(
                x,
                AsExactNumber
            ),
            InExpr x => Membership(x, Write),
            _ => throw new System.NotSupportedException(
                $"A check cannot hold {expression.GetType().Name}."
            ),
        };

    // PostgreSQL binds '~' less tightly than arithmetic, and SQLite more tightly. A widened operand is written as
    // what it widens, so the cast around it does not hide the '~'.
    private static string Arithmetic(SqlExpr operand) =>
        operand switch
        {
            CastExpr cast => Arithmetic(cast.Operand),
            ComplementExpr => "( " + Write(operand) + " )",
            _ => Write(operand),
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

    private static string Comparison(
        ComparisonExpr comparison,
        System.Func<SqlExpr, string> side
    ) =>
        side(comparison.Left)
        + " "
        + SqlOperator.Of(comparison.Operator)
        + " "
        + side(comparison.Right);

    private static string Membership(InExpr membership, System.Func<SqlExpr, string> side) =>
        side(membership.Operand)
        + (membership.Negated ? " NOT IN ( " : " IN ( ")
        + string.Join(" , ", membership.Items.Select(side))
        + " )";

    // Literals alone, one with more digits than a double holds, have no column to say how they compare: PostgreSQL
    // compares two quoted ones as texts, and SQLite reads an unquoted one as a double. Where one of them is converted
    // to a real number, both databases already compare doubles. The others compare as numbers with every digit, which
    // is what PostgreSQL does with an unquoted literal, so a check stored by it keeps its meaning.
    private static bool ComparesLongNumbers(GoodbType type, IReadOnlyList<SqlExpr> operands)
    {
        var sides = operands.Select(Unwrapped).ToList();

        var literals = sides.Select(x =>
            x is ComparedWholeExpr whole ? Unwrapped(whole.Operand) : x
        );

        return type.IsNumeric
            && !sides.Any(x => x is ComparedWholeExpr { To.IsReal: true })
            && literals.All(x => x is LiteralExpr)
            && literals.Cast<LiteralExpr>().Any(x => DecimalLiteral.Sql(x.Text) != x.Text);
    }

    private static SqlExpr Unwrapped(SqlExpr expression) =>
        expression is GroupExpr group ? Unwrapped(group.Inner) : expression;

    // Quoted, so that SQLite does not read the digits as a double first. A whole number converted to a Decimal is
    // already written as one.
    private static string AsExactNumber(SqlExpr side) =>
        Unwrapped(side) is LiteralExpr literal
            ? AsNumber("'" + literal.Text + "'", GoodbType.Decimal)
            : Write(side);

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
