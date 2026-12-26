namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// A check without the casts that <c>@postgres::column_type</c> brings (044): SQLite has no type of a column that a value
/// is converted to.
/// </summary>
internal class UncastCheckSql : PostgreSqlCheckSql
{
    public static new readonly UncastCheckSql Instance = new();

    protected UncastCheckSql() { }

    public override string AsText(ColumnExpr column, string sql) => sql;

    public override string ComparedLiteral(ColumnExpr column, string sql) => sql;

    public override (string Left, string Right) Sides(
        SqlExpr left,
        string leftSql,
        SqlExpr right,
        string rightSql
    ) => (leftSql, rightSql);
}
