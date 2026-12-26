using System;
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

    public virtual string Instant(long utcTicks) => InstantLiteral.Sql(utcTicks);

    public virtual string WallClock(long ticks) => LocalDateTimeLiteral.Sql(ticks);

    public virtual string Date(DateTime date) => DateLiteral.Sql(date);

    public virtual string Time(long ticks) => TimeLiteral.Sql(ticks);

    private static string? Named(GoodbType? type) =>
        type is { } stated ? PostgreSqlRenderer.Instance.TypeName(stated.Name) : null;
}
