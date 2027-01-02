using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Writes a check as the text that has been in databases and migrations since 012: one space between every token,
/// authored parentheses kept, and the sign of a number apart. Changing it would change the definition of an
/// unchanged schema (016 SC-004). The exceptions are a unary <c>+</c>, which is not written, a type that
/// <see cref="PostgreSqlArithmetic"/> says a database needs, and a chain of <c>??</c>, which was one <c>COALESCE</c> inside
/// another before #409 and is read as the same by who compares it with a database.
/// </summary>
/// <remarks>What a database reads otherwise is asked of its <see cref="ICheckSqlDialect"/>.</remarks>
internal sealed class CheckSqlWriter
{
    private readonly ICheckSqlDialect _dialect;

    private CheckSqlWriter(ICheckSqlDialect dialect) => _dialect = dialect;

    public static string Write(SqlExpr condition, ICheckSqlDialect dialect) =>
        new CheckSqlWriter(dialect).Text(condition);

    private string Text(SqlExpr expression) =>
        expression switch
        {
            ColumnExpr x => "\"" + x.Column + "\"",
            LiteralExpr x => Literal(x),
            InstantExpr x => _dialect.Instant(x.UtcTicks),
            WallClockExpr x => _dialect.WallClock(x.Ticks),
            DateExpr x => _dialect.Date(x.Date),
            TimeExpr x => _dialect.Time(x.Ticks),
            SessionExpr x => _dialect.Session(x),
            OwnerRowExpr x => _dialect.OwnerRow(x),
            GroupExpr x => "( " + Text(x.Inner) + " )",
            ComparedWholeExpr x => ComparedWhole(x),
            CoalesceExpr x => Chain(x),
            GuardedExpr x => Guarded(x),
            NotExpr x => "NOT " + Text(x.Operand),
            ArithmeticExpr { Unit: { } unit } x => _dialect.Moved(
                x,
                unit,
                Text(x.Left),
                Text(x.Right)
            ),
            ArithmeticExpr { IsOfDays: true } x => _dialect.Days(
                x,
                Arithmetic(x.Left),
                Arithmetic(x.Right)
            ),
            ArithmeticExpr x => Stated(_dialect.StatedType(x), Arithmetic(x.Left))
                + " "
                + ArithmeticTranslator.Symbol(x.Operator)
                + " "
                + Arithmetic(x.Right),
            NegateExpr x => "- " + Stated(_dialect.StatedType(x), Arithmetic(x.Operand)),
            BitExpr x => Text(x.Left)
                + " "
                + ArithmeticTranslator.Symbol(x.Operator)
                + " "
                + Text(x.Right),
            ComplementExpr x => ArithmeticTranslator.Symbol(PrefixOperator.Complement)
                + " "
                + Arithmetic(x.Operand),
            TextFunctionExpr x => _dialect.TextCall(
                x,
                Text(x.Text),
                x.Argument is null ? null : Text(x.Argument)
            ),
            // Only a project of PostgreSQL alone joins texts in a definition (077).
            ConcatExpr x => AsText(x.Left) + " || " + AsText(x.Right),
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

    private string AsText(SqlExpr operand) =>
        Unwrapped(operand) is ColumnExpr column
            ? _dialect.AsText(column, Text(operand))
            : Text(operand);

    private static string Stated(string? type, string sql) =>
        type is null ? sql : "CAST(" + sql + " AS " + type + ")";

    // The values meet as those of a comparison do, so that what a '@postgres::column_type' column takes is cast.
    private string Chain(CoalesceExpr chain)
    {
        var values = _dialect.ValuesOf(chain);

        return _dialect.Coalesced(
            "COALESCE( " + string.Join(" , ", WrittenSides(values)) + " )",
            chain.Type
        );
    }

    private IEnumerable<string> WrittenSides(IReadOnlyList<SqlExpr> values)
    {
        if (values is [var value, var fallback])
        {
            var (one, other) = Sides(value, fallback, Text);

            return [one, other];
        }

        var typed = values.FirstOrDefault(x => StoredColumn.Of(x)?.ColumnType is not null);

        return values.Select(x =>
            typed is null || ReferenceEquals(x, typed) ? Text(x) : Sides(typed, x, Text).Right
        );
    }

    // A shared part of an optional reference (096), which has no value without the reference.
    private string Guarded(GuardedExpr guarded) =>
        "CASE WHEN "
        + string.Join(" AND ", guarded.Guards.Select(x => Text(x) + " IS NOT NULL"))
        + " THEN "
        + Text(guarded.Value)
        + " END";

    private string ComparedWhole(ComparedWholeExpr whole) =>
        _dialect.ComparedWhole(Text(whole.Operand), whole);

    private string Comparison(ComparisonExpr comparison, Func<SqlExpr, string> side)
    {
        var (left, right) = Sides(comparison.Left, comparison.Right, side);

        return left + " " + SqlOperator.Of(comparison.Operator) + " " + right;
    }

    private string Membership(InExpr membership, Func<SqlExpr, string> side)
    {
        var sides = membership.Items.Select(x => Sides(membership.Operand, x, side)).ToList();

        return sides[0].Left
            + (membership.Negated ? " NOT IN ( " : " IN ( ")
            + string.Join(" , ", sides.Select(x => x.Right))
            + " )";
    }

    private (string Left, string Right) Sides(
        SqlExpr left,
        SqlExpr right,
        Func<SqlExpr, string> side
    ) => _dialect.Sides(left, side(left), right, side(right));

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
            ? _dialect.Converted("'" + literal.Text + "'", GoodbType.Decimal)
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
