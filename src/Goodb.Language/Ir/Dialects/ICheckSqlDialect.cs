using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>What the text of a check needs from a database.</summary>
internal interface ICheckSqlDialect
{
    /// <summary>The SQL name of the type to state for an operand, or <see langword="null"/> where none is.</summary>
    string? StatedType(ArithmeticExpr arithmetic);

    /// <inheritdoc cref="StatedType(ArithmeticExpr)"/>
    string? StatedType(NegateExpr negation);

    /// <summary>A date with a number of days, or the days between two dates, over sides already written (117).</summary>
    string Days(ArithmeticExpr arithmetic, string left, string right);

    /// <summary>An instant with a duration, over sides already written (126).</summary>
    string Moved(ArithmeticExpr arithmetic, DurationUnit unit, string instant, string count);

    /// <summary>A whole number compared as another type, over an operand already written.</summary>
    string ComparedWhole(string sql, ComparedWholeExpr whole);

    /// <summary>A column or a literal converted to a number type, so that it compares as one.</summary>
    string Converted(string sql, Schema.GoodbType to);

    /// <summary>A column, already written, where a text of it is wanted (044).</summary>
    string AsText(ColumnExpr column, string sql);

    /// <summary>
    /// A function of a text (124), over a text and what it looks for that are already written: the SQL that the same call
    /// has in a query, wherever a check takes it.
    /// </summary>
    string TextCall(TextFunctionExpr call, string text, string? sought);

    /// <summary>A literal, already written, that is compared with the column (044).</summary>
    string ComparedLiteral(ColumnExpr column, string sql);

    /// <summary>Two operands, already written, as they meet in a comparison (044).</summary>
    (string Left, string Right) Sides(SqlExpr left, string leftSql, SqlExpr right, string rightSql);

    /// <summary>The values that one <c>COALESCE</c> has for a chain of <c>??</c>.</summary>
    IReadOnlyList<SqlExpr> ValuesOf(CoalesceExpr chain);

    /// <summary>A <c>COALESCE</c>, already written, as a value of its type (078).</summary>
    string Coalesced(string sql, Schema.GoodbType type);

    string Instant(long utcTicks);

    string WallClock(long ticks);

    string Date(DateTime date);

    string Time(long ticks);

    /// <summary>The session value of a policy; a database without settings has no policy to write.</summary>
    string Session(SessionExpr value);

    /// <summary>The row of the owner of a row, which the policy of the table of a collection asks for (048).</summary>
    string OwnerRow(OwnerRowExpr owner);

    /// <summary>The number of bytes of a column of <c>Bytes</c> (054).</summary>
    string ByteLength(string column);
}
