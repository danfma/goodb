using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Translation.Sqlite;

/// <inheritdoc cref="IDatabaseTranslation"/>
internal sealed class SqliteTranslation : IDatabaseTranslation
{
    private SqliteTranslation() { }

    public static SqliteTranslation Instance { get; } = new();

    public DatabaseName Database => DatabaseName.Sqlite;

    public SqlDialects Dialect => SqlDialects.Sqlite;

    public string DialectName => "sqlite";

    public string SkippedNote(string where) =>
        $"{where}: this 'sql' block is for PostgreSQL alone: nothing of it runs on SQLite.";

    // SQLite holds in the statement of a table every constraint that it was given of its own.
    public IReadOnlyList<ConstraintDef> ConstraintsKept(PhysicalTable table) =>
        [.. table.Constraints.Where(x => x.IsIn(DatabaseName.Sqlite))];

    public string Written(TableRef table, ConstraintDef constraint) =>
        SqliteRenderer.Instance.Render(new CreateTableStatement(table, [], [constraint]));

    public string? Written(TableRef table, IndexDef index) =>
        index.IsPostgreSqlOnly
            ? null
            : SqliteRenderer.Instance.Render(
                new CreateIndexStatement(table, index, IfNotExists: false)
            );

    public IReadOnlyList<IndexDef> IndexesKept(PhysicalTable table) => SqliteIndexes.Held(table);

    public bool ConditionReads(IndexDef index, string column) =>
        IndexConditions.Reads(index, column, SqliteRenderer.Instance);

    public bool ConditionReads(ConstraintDef constraint, string column) =>
        IndexConditions.Reads(constraint, column, SqliteRenderer.Instance);

    public string? Written(PolicyDef policy) => null;

    public string? SettingOf(string name) => null;

    // Tables and indexes are names of the database and columns names of their table, both without regard to the case of
    // letters.
    // A constraint has no name that another could not have.
    public bool NamesClash(IReadOnlyList<PhysicalTable> tables)
    {
        var names = tables
            .Select(x => SqliteRenderer.TableName(x.Table))
            .Concat(tables.SelectMany(SqliteIndexes.NamesOf))
            .ToList();

        return Repeats(names)
            || tables.Any(x => HasTwoKeys(x) || Repeats(x.Columns.Select(c => c.Definition.Name)));
    }

    public IDatabaseEvolution Begin(NamingConvention convention) => new SqliteEvolution();

    private static bool Repeats(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(SqliteNameComparer.Instance);

        return !names.All(seen.Add);
    }

    private static bool HasTwoKeys(PhysicalTable table) =>
        table.Constraints.Count(x => x.Kind == ConstraintIrKind.PrimaryKey) > 1;
}
