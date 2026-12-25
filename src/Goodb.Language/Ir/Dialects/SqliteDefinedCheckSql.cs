namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// A check that states what PostgreSQL does and compares as SQLite does, which the schema snapshot records for the
/// migration engine to rewrite (031: until that engine goes).
/// </summary>
internal sealed class SqliteDefinedCheckSql : PostgreSqlCheckSql
{
    public static new readonly SqliteDefinedCheckSql Instance = new();

    public override string ComparedWhole(string sql, ComparedWholeExpr whole) =>
        SqliteRenderer.Instance.DefinedWhole(sql, whole);
}
