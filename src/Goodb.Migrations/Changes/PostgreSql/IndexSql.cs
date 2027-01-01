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
                x.Index.IsUnique ? Repeated(x)
                    : x.Index.Period is { } period ? Overlapping(x, period)
                    : null
            ),
            // Its index is that of a constraint, and goes with it (108).
            DropIndex { Index.Period: not null } x => new ChangeSql(
                $"ALTER TABLE {Renderer.QualifyTable(x.Table)} DROP CONSTRAINT IF EXISTS {Renderer.Quote(x.Index.Name)}",
                source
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
        var names = change.Index.Columns.Select(Renderer.KeyInStatement).ToList();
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

    // The rows are told apart by where they are, as what the change knows of the table is its rule alone.
    private static RowsThatRefuse Overlapping(CreateIndex change, PeriodDef period)
    {
        var table = Renderer.QualifyTable(change.Table);

        var alike = change
            .Index.Columns.Select(x => x.Column!)
            .Where(x => x != period.Start && x != period.End)
            .ToList();

        string Of(string row, string column) => $"{row}.{Renderer.Quote(column)}";

        string RangeOf(string row) =>
            $"{period.Range.Name}({Of(row, period.Start)}, {Of(row, period.End)})";

        var rows = change.Index.Condition is { } condition
            ? $"(SELECT ctid, * FROM {table} WHERE ({Renderer.IndexCondition(condition)}))"
            : $"(SELECT ctid, * FROM {table})";

        var pairs = alike
            .Select(x => $"{Of("one", x)} = {Of("other", x)}")
            .Append($"{RangeOf("one")} && {RangeOf("other")}")
            .Prepend("one.ctid < other.ctid");

        var said = alike.Count == 0 ? "" : $" and are alike in ({string.Join(", ", alike)})";

        return new RowsThatRefuse(
            "23P01",
            $"{table} has rows whose periods ({period.Start}, {period.End}) overlap{said}.",
            $"SELECT one.*, other.* FROM {rows} AS one JOIN {rows} AS other ON {string.Join(" AND ", pairs)};"
        );
    }

    // A null repeats nothing, unless it is one value to the index.
    private static IEnumerable<string> PresentIn(IndexDef index, IReadOnlyList<string> keys) =>
        index.AreNullsSame ? ["true"] : keys.Select(x => x + " IS NOT NULL");
}
