using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using static Goodb.PostgreSql.PostgreSqlText;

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

    /// <summary>
    /// Removes one whose nulls are the same, which <c>adopt</c> may have taken from a constraint of the table: PostgreSQL
    /// drops the index of a constraint with it alone (101). A check or a foreign key may have the name too, and stays.
    /// </summary>
    public static IReadOnlyList<ChangeSql> DropOfSameNulls(DropIndex change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);

        var body =
            "DECLARE target name; BEGIN "
            + $"FOR target IN SELECT k.conname {ConstraintCatalog.Of(table, 'u')} "
            + $"AND k.conname = {Literal(change.Index.Name)}::name "
            + $"LOOP {ConstraintCatalog.Drop(table, "target")} END LOOP; END";

        return [new ChangeSql(Block(body), source), Of(change, source)];
    }

    private static string Qualified(IndexChange change) =>
        change.Table.Schema is { } schema
            ? $"{Renderer.Quote(schema)}.{Renderer.Quote(change.Index.Name)}"
            : Renderer.Quote(change.Index.Name);

    private static RowsThatRefuse Repeated(CreateIndex change)
    {
        var table = Renderer.QualifyTable(change.Table);
        var names = change.Index.Columns.Select(Renderer.IndexKey).ToList();
        var listed = string.Join(", ", names);

        var present = PresentIn(change.Index, names);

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

    // A null repeats nothing, unless it is one value to the index.
    private static IEnumerable<string> PresentIn(IndexDef index, IReadOnlyList<string> keys) =>
        index.AreNullsSame ? ["true"] : keys.Select(x => x + " IS NOT NULL");
}
