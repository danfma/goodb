using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Writes a check as the text that has been in databases and migrations since 012: one space between every token,
/// authored parentheses kept, and the sign of a number apart. Changing it would change the definition of an
/// unchanged schema (016 SC-004). The exceptions are a unary <c>+</c>, which is not written, and a type that
/// <see cref="CheckArithmetic"/> says a database needs.
/// </summary>
/// <remarks>
/// The text is neutral: PostgreSQL runs it and the SQLite renderers rewrite the few forms they read otherwise. They
/// can only rewrite a conversion of a column or a literal, so a check that converts a computed whole number also has
/// the text that the SQLite dialect writes from the tree.
/// </remarks>
internal sealed class CheckSqlWriter
{
    private readonly CheckArithmetic _arithmetic;

    private readonly Func<string, ComparedWholeExpr, string> _comparedWhole;

    private bool _convertsComputedWhole;

    private CheckSqlWriter(
        CheckArithmetic arithmetic,
        Func<string, ComparedWholeExpr, string> comparedWhole
    )
    {
        _arithmetic = arithmetic;
        _comparedWhole = comparedWhole;
    }

    public static CheckText Write(SqlExpr condition, IReadOnlyDictionary<string, GoodbType> columns)
    {
        var arithmetic = new CheckArithmetic(columns);
        var neutral = new CheckSqlWriter(arithmetic, (sql, whole) => AsNumber(sql, whole.To));
        var sql = neutral.Text(condition);

        if (!neutral._convertsComputedWhole)
        {
            return new CheckText(sql, null);
        }

        var sqlite = new CheckSqlWriter(arithmetic, SqliteRenderer.Instance.DefinedWhole);

        return new CheckText(sql, sqlite.Text(condition));
    }

    private string Text(SqlExpr expression) =>
        expression switch
        {
            ColumnExpr x => "\"" + x.Column + "\"",
            LiteralExpr x => Literal(x),
            InstantExpr x => InstantLiteral.Sql(x.UtcTicks),
            WallClockExpr x => LocalDateTimeLiteral.Sql(x.Ticks),
            DateExpr x => DateLiteral.Sql(x.Date),
            TimeExpr x => TimeLiteral.Sql(x.Ticks),
            GroupExpr x => "( " + Text(x.Inner) + " )",
            ComparedWholeExpr x => ComparedWhole(x),
            NotExpr x => "NOT " + Text(x.Operand),
            ArithmeticExpr x => Stated(_arithmetic.StatedType(x), Arithmetic(x.Left))
                + " "
                + ArithmeticTranslator.Symbol(x.Operator)
                + " "
                + Arithmetic(x.Right),
            NegateExpr x => "- " + Stated(_arithmetic.StatedType(x), Arithmetic(x.Operand)),
            BitExpr x => Text(x.Left)
                + " "
                + ArithmeticTranslator.Symbol(x.Operator)
                + " "
                + Text(x.Right),
            ComplementExpr x => ArithmeticTranslator.Symbol(PrefixOperator.Complement)
                + " "
                + Arithmetic(x.Operand),
            // Where a wider number needs a word in a definition, the operation that needs it writes it.
            CastExpr x => Text(x.Operand),
            LogicalExpr x => Text(x.Left)
                + (x.Operator == LogicalOperator.And ? " AND " : " OR ")
                + Text(x.Right),
            ComparisonExpr x when ComparesLongNumbers(x.Type, [x.Left, x.Right]) => Comparison(
                x,
                AsExactNumber
            ),
            ComparisonExpr x => Comparison(x, Text),
            IsNullExpr x => Text(x.Operand) + (x.Negated ? " IS NOT NULL" : " IS NULL"),
            InExpr { Items.Count: 0 } x => x.Negated ? "TRUE" : "FALSE",
            InExpr x when ComparesLongNumbers(x.Type, [x.Operand, .. x.Items]) => Membership(
                x,
                AsExactNumber
            ),
            InExpr x => Membership(x, Text),
            _ => throw new NotSupportedException(
                $"A check cannot hold {expression.GetType().Name}."
            ),
        };

    // PostgreSQL binds '~' less tightly than arithmetic, and SQLite more tightly. A widened operand is written as
    // what it widens, so the cast around it does not hide the '~'.
    private string Arithmetic(SqlExpr operand) =>
        operand switch
        {
            CastExpr cast => Arithmetic(cast.Operand),
            ComplementExpr => "( " + Text(operand) + " )",
            _ => Text(operand),
        };

    private static string Stated(GoodbType? type, string sql) =>
        type is { } stated
            ? "CAST("
                + sql
                + stated.Name switch
                {
                    "Int" => " AS integer)",
                    "Long" => " AS bigint)",
                    _ => " AS double precision)",
                }
            : sql;

    private string ComparedWhole(ComparedWholeExpr whole)
    {
        // A Double is written the same way for both, so SQLite reads it as it is.
        _convertsComputedWhole |=
            whole.To.Name != "Double"
            && Unwrapped(whole.Operand) is not (ColumnExpr or LiteralExpr);

        return _comparedWhole(Text(whole.Operand), whole);
    }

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
            _ => throw new NotSupportedException($"A check cannot compare as {type}."),
        };

    private static string Comparison(ComparisonExpr comparison, Func<SqlExpr, string> side) =>
        side(comparison.Left)
        + " "
        + SqlOperator.Of(comparison.Operator)
        + " "
        + side(comparison.Right);

    private static string Membership(InExpr membership, Func<SqlExpr, string> side) =>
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
    private string AsExactNumber(SqlExpr side) =>
        Unwrapped(side) is LiteralExpr literal
            ? AsNumber("'" + literal.Text + "'", GoodbType.Decimal)
            : Text(side);

    private static string Literal(LiteralExpr literal) =>
        literal.Kind switch
        {
            LiteralKind.Text => "'" + literal.Text.Replace("'", "''") + "'",
            LiteralKind.Boolean => literal.Text.ToUpperInvariant(),
            _ => literal.Text.StartsWith("-", StringComparison.Ordinal)
                ? "- " + literal.Text.Substring(1)
                : literal.Text,
        };
}

/// <summary>The text of a check.</summary>
/// <param name="Sql">The neutral definition.</param>
/// <param name="SqliteSql">What SQLite runs instead, where rewriting <paramref name="Sql"/> cannot give it.</param>
internal sealed record CheckText(string Sql, string? SqliteSql);
