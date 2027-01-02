using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The casts of PostgreSQL between what a statement holds and columns that <c>@postgres::column_type</c> typed (044). A
/// column is never cast to be compared, so that its index is used; what meets it is.
/// </summary>
internal static class PostgreSqlColumnCasts
{
    /// <summary>
    /// The casts that two operands of a comparison take. Between a column and a value, the value takes that of the
    /// column; between two columns of different types, the one that stands lower in the key of its table takes that of the other.
    /// </summary>
    public static (string? Left, string? Right) Between(SqlExpr left, SqlExpr right)
    {
        var one = StoredColumn.Of(left);
        var other = StoredColumn.Of(right);

        if (one?.ColumnType == other?.ColumnType)
        {
            return (null, null);
        }

        if (other is null)
        {
            return (null, TypeOf(one!));
        }

        if (one is null)
        {
            return (TypeOf(other), null);
        }

        if (one.Key != other.Key)
        {
            return one.Key > other.Key ? (null, TypeOf(one)) : (TypeOf(other), null);
        }

        return one.ColumnType is null ? (TypeOf(other), null) : (null, TypeOf(one));
    }

    /// <summary>Both operands, already written, as they meet in a comparison.</summary>
    public static (string Left, string Right) Sides(
        SqlExpr left,
        string leftSql,
        SqlExpr right,
        string rightSql
    )
    {
        var (toLeft, toRight) = Between(left, right);

        var one = toLeft is null ? leftSql : Cast(leftSql, left, toLeft);
        var other = toRight is null ? rightSql : Cast(rightSql, right, toRight);

        // A literal takes the type of what it meets by itself, but a Uuid is stored in lower case.
        return (Lowered(one, left, right), Lowered(other, right, left));
    }

    /// <summary>The type that a value of the column is cast to.</summary>
    public static string TypeOf(StoredColumn column) =>
        column.ColumnType is { } type
            ? new ColumnCast(type, column.ValueType).Sql
            : PostgreSqlRenderer.Instance.TypeName(column.ValueType.Name);

    /// <summary>
    /// The type that an argument of a function of the database is cast to: the column type of the parameter (062), or
    /// that of its GoodbQL type. What looks for the functions in a database asks with it.
    /// </summary>
    public static string TypeOf(FunctionParameter parameter) =>
        parameter.ColumnType is { } type
            ? new ColumnCast(type, GoodbType.From(parameter.DslType)).Sql
            : PostgreSqlRenderer.Instance.TypeName(parameter.DslType);

    /// <summary>
    /// The value of <paramref name="expression"/>, written as <paramref name="sql"/>, cast to
    /// <paramref name="type"/>. A literal is left: PostgreSQL reads it as the type of what it meets.
    /// </summary>
    public static string Cast(string sql, SqlExpr expression, string type) =>
        expression switch
        {
            LiteralExpr => sql,
            ColumnExpr or ParamExpr or WrittenValueExpr => sql + "::" + type,
            GroupExpr { Inner: ColumnExpr or ParamExpr or WrittenValueExpr } => sql + "::" + type,
            _ => "CAST(" + sql + " AS " + type + ")",
        };

    /// <summary>A column read as text, as a function of texts takes it.</summary>
    public static string ReadAsText(string sql, DatabaseColumnType? columnType) =>
        columnType is { IsText: false } ? sql + "::text" : sql;

    /// <summary>A value, already written, as a function of texts takes it: one of a column of another type is cast.</summary>
    public static string AsText(string sql, SqlExpr expression) =>
        StoredColumn.Of(expression) is { ColumnType: { IsText: false } }
            ? Cast(sql, expression, "text")
            : sql;

    /// <summary>A literal that is compared with the column, or stored in it.</summary>
    public static string LiteralFor(
        DatabaseColumnType? columnType,
        GoodbType valueType,
        string sql
    ) => columnType is not null && valueType.Name == "Uuid" ? sql.ToLowerInvariant() : sql;

    private static string Lowered(string sql, SqlExpr expression, SqlExpr other) =>
        expression is LiteralExpr or FilledExpr && StoredColumn.Of(other) is { } column
            ? LiteralFor(column.ColumnType, column.ValueType, sql)
            : sql;
}
