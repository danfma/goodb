using System;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The text of one check as SQLite reads it. Its conversions depend on the whole check: where one of them converts
/// something computed, every whole number is converted as a statement converts it.
/// </summary>
internal sealed class SqliteCheckSql : PostgreSqlCheckSql
{
    // What a conversion is rewritten for when the check converts nothing computed: a column, a text or a number.
    private static readonly Regex ColumnOrLiteral = new(
        @"^(?:""[^""]*""|'(?:[^']|'')*'|(?:- )?\d+(?:\.\d+)?)$"
    );

    private readonly bool _convertsComputed;

    private SqliteCheckSql(bool convertsComputed) => _convertsComputed = convertsComputed;

    /// <summary>A check whose only conversions are those of a column or a literal, as that of a bound.</summary>
    public static SqliteCheckSql ForOperands { get; } = new(false);

    // SQLite has no type of a column that a value is converted to, so that a check has none of the casts of
    // '@postgres::column_type' (044).
    public override string AsText(ColumnExpr column, string sql) => sql;

    // SQLite takes no subquery in a CHECK, so 'ends_with' computes there what the one of a query does, with the text and
    // what is sought written twice.
    public override string TextCall(TextFunctionExpr call, string text, string? sought) =>
        call.Function == TextFunction.EndsWith
            ? $"(substr({text}, length({text}) - length({sought}) + 1) = {sought})"
            : SqliteRenderer.TextCall(call.Function, text, sought ?? string.Empty);

    public override string ComparedLiteral(ColumnExpr column, string sql) => sql;

    public override (string Left, string Right) Sides(
        SqlExpr left,
        string leftSql,
        SqlExpr right,
        string rightSql
    ) => (leftSql, rightSql);

    // 'length' of a BLOB counts its bytes; 'octet_length' is not in every SQLite.
    public override string ByteLength(string column) => "length(" + column + ")";

    public override string Days(ArithmeticExpr arithmetic, string left, string right) =>
        SqliteRenderer.Days(arithmetic, left, right);

    public override string Moved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    ) => SqliteRenderer.Moved(arithmetic, unit, instant, count);

    public override string ComparedWhole(string sql, ComparedWholeExpr whole) =>
        _convertsComputed
            ? SqliteRenderer.Instance.DefinedWhole(sql, whole)
            : Converted(sql, whole.To);

    // The COLLATE is needed because a CAST of a column keeps that column's collation.
    public override string Converted(string sql, GoodbType to) =>
        to.Name switch
        {
            "Decimal" when ColumnOrLiteral.IsMatch(sql) => "CAST("
                + sql
                + " AS TEXT) COLLATE "
                + SqliteRenderer.DecimalCollation,
            "Float" when ColumnOrLiteral.IsMatch(sql) => "goodb_single(" + sql + ")",
            _ => base.Converted(sql, to),
        };

    public override string Session(SessionExpr value) =>
        throw new NotSupportedException("SQLite has no settings of a session.");

    // A whole number that stands for a Double, a literal or a column, stays whole here, and would divide as one.
    public override string Coalesced(string sql, GoodbType type) =>
        type == GoodbType.Double ? "CAST( " + sql + " AS REAL )" : sql;

    public override string Instant(long utcTicks) =>
        SqliteRenderer.BareLiterals(base.Instant(utcTicks));

    public override string WallClock(long ticks) =>
        SqliteRenderer.BareLiterals(base.WallClock(ticks));

    public override string Date(DateTime date) => SqliteRenderer.BareLiterals(base.Date(date));

    public override string Time(long ticks) => SqliteRenderer.BareLiterals(base.Time(ticks));

    public static SqliteCheckSql For(SqlExpr condition) => new(ConvertsComputed(condition));

    /// <summary>
    /// Whether the check converts to a <c>Decimal</c> or a <c>Float</c> something that is not directly a column or a
    /// literal; a column in parentheses counts.
    /// </summary>
    private static bool ConvertsComputed(SqlExpr condition)
    {
        var probe = new Probe();
        CheckSqlWriter.Write(condition, probe);

        return probe.Found;
    }

    // Written as PostgreSQL has it, to see which conversions the writer comes to.
    private sealed class Probe : PostgreSqlCheckSql
    {
        public bool Found { get; private set; }

        public override string ComparedWhole(string sql, ComparedWholeExpr whole)
        {
            Found |=
                whole.To != GoodbType.Double && whole.Operand is not (ColumnExpr or LiteralExpr);

            return base.ComparedWhole(sql, whole);
        }
    }

    public override string OwnerRow(OwnerRowExpr owner) =>
        throw new NotSupportedException("SQLite has no policies.");
}
