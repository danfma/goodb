using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Views;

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

    public string Written(ColumnDef column) =>
        SqliteRenderer.Instance.ColumnDefinition(column, tableKey: null);

    public IReadOnlyList<DatabaseChange> Having(
        ColumnDef column,
        TableRef table,
        IReadOnlyList<DatabaseChange> changes
    ) =>
        [
            .. changes.Select(x =>
                x is AlterSqliteTable alter && alter.After.Table == table ? alter.Having(column) : x
            ),
        ];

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

    public string NameInDatabase(TableRef table) => SqliteRenderer.TableName(table);

    public IDatabaseEvolution Begin(NamingConvention convention) => new SqliteEvolution();

    public string Written(ResolvedView view) =>
        SqliteRenderer.Instance.CreateView(
            view.Name,
            view.Columns,
            view.Statement,
            view.Binds,
            view.IsMaterialized
        );

    public IReadOnlyList<IndexDef> IndexesKept(ResolvedView view) =>
        view.IndexesIn(SqliteRenderer.Instance);

    // Every one of them, whatever it reads. Whether a table is rebuilt is known once the database is read, and SQLite
    // reads all of its views when one is altered: the shell that runs a script fails there on a view that calls a
    // function of Goodb.
    // Every statement gives a change of each table, most of which run nothing.
    public bool StandsInTheWay(ResolvedView view, DatabaseChange change) =>
        change is RenameSqliteTable or DropSqliteTable
        || change is AlterSqliteTable alteration
            && SqliteAlterationPlanner.Of(alteration) is not null
        || (
            change is CreateTable made
            && SqliteNameComparer.Instance.Equals(
                SqliteRenderer.TableName(made.Table.Table),
                SqliteRenderer.TableName(view.Name)
            )
        );

    private static bool Repeats(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(SqliteNameComparer.Instance);

        return !names.All(seen.Add);
    }

    private static bool HasTwoKeys(PhysicalTable table) =>
        table.Constraints.Count(x => x.Kind == ConstraintIrKind.PrimaryKey) > 1;
}
