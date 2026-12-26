using System;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>What the text of a check needs from a database.</summary>
internal interface ICheckSqlDialect
{
    /// <summary>The SQL name of the type to state for an operand, or <see langword="null"/> where none is.</summary>
    string? StatedType(ArithmeticExpr arithmetic);

    /// <inheritdoc cref="StatedType(ArithmeticExpr)"/>
    string? StatedType(NegateExpr negation);

    /// <summary>A whole number compared as another type, over an operand already written.</summary>
    string ComparedWhole(string sql, ComparedWholeExpr whole);

    /// <summary>A column or a literal converted to a number type, so that it compares as one.</summary>
    string Converted(string sql, Schema.GoodbType to);

    string Instant(long utcTicks);

    string WallClock(long ticks);

    string Date(DateTime date);

    string Time(long ticks);

    /// <summary>The session value of a policy; a database without settings has no policy to write.</summary>
    string Session(SessionExpr value);
}
