using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>The changes of indexes on PostgreSQL (063).</summary>
internal static class IndexSql
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public static ChangeSql Of(IndexChange change, StatementSource source) =>
        change switch
        {
            CreateIndex x => new CreateIndexSql(
                Renderer.Render(new CreateIndexStatement(x.Table, x.Index, IfNotExists: false)),
                source,
                x.Index.IsUnique ? Repeated(x) : null
            ),
            DropIndex x => new ChangeSql($"DROP INDEX IF EXISTS {Qualified(x)}", source),
            RenameIndex x => new ChangeSql(
                $"ALTER INDEX IF EXISTS {Qualified(x)} RENAME TO {Renderer.Quote(x.Name)}",
                source
            ),
            _ => throw new NotSupportedException($"Unknown change: {change.GetType().Name}"),
        };

    private static string Qualified(IndexChange change) =>
        change.Table.Schema is { } schema
            ? $"{Renderer.Quote(schema)}.{Renderer.Quote(change.Index.Name)}"
            : Renderer.Quote(change.Index.Name);

    private static RowsThatRefuse Repeated(CreateIndex change)
    {
        var table = Renderer.QualifyTable(change.Table);
        var names = change.Index.Columns.Select(x => Renderer.Quote(x.Column)).ToList();
        var listed = string.Join(", ", names);
        var present = names.Select(x => x + " IS NOT NULL");

        var taken = change.Index.Condition is { } condition
            ? present.Append($"({Renderer.IndexCondition(condition)})")
            : present;

        return new RowsThatRefuse(
            "23505",
            $"{table} has rows that repeat ({listed}), which has to be unique.",
            $"SELECT {listed}, count(*) FROM {table} WHERE {string.Join(" AND ", taken)} "
                + $"GROUP BY {listed} HAVING count(*) > 1;"
        );
    }
}
