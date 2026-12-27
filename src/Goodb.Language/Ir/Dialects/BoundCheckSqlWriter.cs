using System;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>Writes the checks of bounds, of a list of values, of a length and of columns that go together.</summary>
internal static class BoundCheckSqlWriter
{
    public static string Write(CheckCondition condition, ICheckSqlDialect dialect) =>
        condition switch
        {
            BoundCondition x => string.Join(
                " AND ",
                x.Bounds.Select(bound =>
                    Bounded(x.Column, dialect, bound.Literal)
                    + " "
                    + SqlOperator.Of(bound.Operator)
                    + " "
                    + dialect.ComparedLiteral(
                        x.Column,
                        Literal(bound.Literal, x.Column.Type, dialect)
                    )
                )
            ),
            OneOfCondition x => Bounded(x.Column, dialect, [.. x.Values.Select(v => v.Value)])
                + " IN ("
                + string.Join(
                    ", ",
                    x.Values.Select(v =>
                        dialect.ComparedLiteral(x.Column, Listed(v, x.Column.Type, dialect))
                    )
                )
                + ")",
            LengthCondition x => string.Join(
                " AND ",
                x.Bounds.Select(bound =>
                    Length(x.Column, dialect)
                    + " "
                    + SqlOperator.Of(bound.Operator)
                    + " "
                    + bound.Literal
                )
            ),
            AllOrNoneCondition x => "("
                + string.Join(" AND ", x.Columns.Select(c => Quoted(c) + " IS NULL"))
                + ") OR ("
                + string.Join(" AND ", x.Columns.Select(c => Quoted(c) + " IS NOT NULL"))
                + ")",
            _ => throw new NotSupportedException($"No bounds in {condition.GetType().Name}."),
        };

    private static string Quoted(ColumnExpr column) => "\"" + column.Column + "\"";

    // Characters of a text, bytes of a Bytes.
    private static string Length(ColumnExpr column, ICheckSqlDialect dialect) =>
        column.Type.IsBinary
            ? dialect.ByteLength(Quoted(column))
            : "length(" + dialect.AsText(column, Quoted(column)) + ")";

    // A bound of a whole number that no double holds is compared as a Decimal, which SQLite would otherwise not do.
    private static string Bounded(
        ColumnExpr column,
        ICheckSqlDialect dialect,
        params string[] bounds
    )
    {
        var isLong =
            column.Type.IsInteger && bounds.Any(x => x.Contains(".") && DecimalLiteral.Sql(x) != x);

        return isLong ? dialect.Converted(Quoted(column), GoodbType.Decimal) : Quoted(column);
    }

    // A value of a list: a text is quoted, unless the type says how the literal is written.
    private static string Listed(ConstraintArg value, GoodbType type, ICheckSqlDialect dialect) =>
        value.IsString && !IsWrittenByType(type)
            ? Text(value.Value)
            : Literal(value.Value, type, dialect);

    private static bool IsWrittenByType(GoodbType type) =>
        type.Name is "DateTime" or "LocalDateTime" or "Date" or "Time" or "Uuid";

    // A literal as written; SchemaValidator has refused one that is not of its type.
    private static string Literal(string value, GoodbType type, ICheckSqlDialect dialect) =>
        type.Name switch
        {
            "DateTime" when InstantLiteral.TryParse(value, out var ticks) => dialect.Instant(ticks),
            "LocalDateTime" when LocalDateTimeLiteral.TryParse(value, out var ticks) =>
                dialect.WallClock(ticks),
            "Date" when DateLiteral.TryParse(value, out var date) => dialect.Date(date),
            "Time" when TimeLiteral.TryParse(value, out var ticks) => dialect.Time(ticks),
            "Decimal" => DecimalLiteral.Sql(value),
            "Uuid" when UuidLiteral.TryParse(value, out var id) => UuidLiteral.Sql(id),
            "Byte" or "Short" or "Int" or "Long" when value.Contains(".") => DecimalLiteral.Sql(
                value
            ),
            _ => value,
        };

    private static string Text(string value) => "'" + value.Replace("'", "''") + "'";
}
