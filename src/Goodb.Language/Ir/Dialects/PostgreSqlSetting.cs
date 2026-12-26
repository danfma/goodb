namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>How PostgreSQL reads the value of a session from the setting that holds it (041).</summary>
internal static class PostgreSqlSetting
{
    /// <summary>
    /// The value with its type. A setting that was never set is null, and one whose transaction is over is empty; both
    /// read as null, which matches no row. The name is one that <c>session</c> accepts, without a quote.
    /// </summary>
    public static string Read(SessionExpr value) =>
        "NULLIF(current_setting('"
        + value.Setting
        + "', true), '')::"
        + PostgreSqlRenderer.Instance.TypeName(value.Type.Name);

    /// <summary>The value as the default of a column, which no assignment casts to a type of its own (044).</summary>
    public static string Default(SessionExpr value, ColumnCast? cast) =>
        cast is null ? Read(value) : "(" + Read(value) + ")::" + cast.Sql;
}
