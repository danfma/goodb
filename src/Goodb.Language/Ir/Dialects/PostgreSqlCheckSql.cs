using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>The text of a check as PostgreSQL reads it.</summary>
internal class PostgreSqlCheckSql : ICheckSqlDialect
{
    public static readonly PostgreSqlCheckSql Instance = new();

    public string? StatedType(ArithmeticExpr arithmetic) =>
        Named(PostgreSqlArithmetic.StatedType(arithmetic));

    public string? StatedType(NegateExpr negation) =>
        Named(PostgreSqlArithmetic.StatedType(negation));

    public virtual string Days(ArithmeticExpr arithmetic, string left, string right) =>
        left + " " + ArithmeticTranslator.Symbol(arithmetic.Operator) + " " + right;

    public virtual string Moved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    ) => PostgreSqlDuration.Moved(arithmetic, unit, instant, count);

    public virtual string ComparedWhole(string sql, ComparedWholeExpr whole) =>
        Converted(sql, whole.To);

    public virtual string Converted(string sql, GoodbType to) =>
        "CAST("
        + sql
        + to.Name switch
        {
            "Decimal" => " AS numeric)",
            "Float" => " AS real)",
            "Double" => " AS double precision)",
            _ => throw new NotSupportedException($"A check cannot compare as {to}."),
        };

    // In a subquery PostgreSQL reads the setting once for a statement, and not once for every row.
    public virtual string Session(SessionExpr value) =>
        "(SELECT " + PostgreSqlSetting.Read(value) + ")";

    public virtual string OwnerRow(OwnerRowExpr owner)
    {
        // A table of items with the name of the alias would be hidden by it, and every row would match itself.
        var alias = PostgreSqlRenderer.Instance.Quote(
            owner.Items.Name == "goodb_owner" ? "goodb_owner_row" : "goodb_owner"
        );
        var items = PostgreSqlRenderer.Instance.Quote(owner.Items.Name);

        return "EXISTS (SELECT 1 FROM "
            + PostgreSqlRenderer.Instance.QualifyTable(owner.Owner)
            + " AS "
            + alias
            + " WHERE "
            + string.Join(
                " AND ",
                owner.Columns.Select(x =>
                    alias
                    + "."
                    + PostgreSqlRenderer.Instance.Quote(x.Referenced)
                    + " = "
                    + items
                    + "."
                    + PostgreSqlRenderer.Instance.Quote(x.Column)
                )
            )
            + ")";
    }

    public virtual string AsText(ColumnExpr column, string sql) =>
        PostgreSqlColumnCasts.ReadAsText(sql, column.ColumnType);

    public virtual string TextCall(TextFunctionExpr call, string text, string? sought) =>
        PostgreSqlRenderer.TextCall(
            call.Function,
            PostgreSqlColumnCasts.AsText(text, call.Text),
            call.Argument is null
                ? string.Empty
                : PostgreSqlColumnCasts.AsText(sought!, call.Argument)
        );

    public virtual string ComparedLiteral(ColumnExpr column, string sql) =>
        PostgreSqlColumnCasts.LiteralFor(column.ColumnType, column.Type, sql);

    public virtual (string Left, string Right) Sides(
        SqlExpr left,
        string leftSql,
        SqlExpr right,
        string rightSql
    ) => PostgreSqlColumnCasts.Sides(left, leftSql, right, rightSql);

    public virtual IReadOnlyList<SqlExpr> ValuesOf(CoalesceExpr chain) =>
        CoalesceChain.ValuesOf(chain);

    public virtual string Coalesced(string sql, GoodbType type) => sql;

    public virtual string Instant(long utcTicks) => InstantLiteral.Sql(utcTicks);

    public virtual string WallClock(long ticks) => LocalDateTimeLiteral.Sql(ticks);

    public virtual string Date(DateTime date) => DateLiteral.Sql(date);

    public virtual string Time(long ticks) => TimeLiteral.Sql(ticks);

    public virtual string ByteLength(string column) => "octet_length(" + column + ")";

    private static string? Named(GoodbType? type) =>
        type is { } stated ? PostgreSqlRenderer.Instance.TypeName(stated.Name) : null;
}
