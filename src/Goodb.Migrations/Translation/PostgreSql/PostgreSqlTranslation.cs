using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <inheritdoc cref="IDatabaseTranslation"/>
internal sealed class PostgreSqlTranslation : IDatabaseTranslation
{
    private PostgreSqlTranslation() { }

    public static PostgreSqlTranslation Instance { get; } = new();

    public DatabaseName Database => DatabaseName.PostgreSql;

    public SqlDialects Dialect => SqlDialects.PostgreSql;

    public string DialectName => "postgres";

    public string SkippedNote(string where) =>
        $"{where}: this 'sql' block is for SQLite alone: nothing of it runs on PostgreSQL.";

    public IReadOnlyList<ConstraintDef> ConstraintsKept(PhysicalTable table) =>
        FoldedConstraints.KeptByPostgreSql(table.Constraints);

    public string Written(TableRef table, ConstraintDef constraint) =>
        PostgreSqlRenderer.Instance.Render(new CreateTableStatement(table, [], [constraint]));

    public string? Written(TableRef table, IndexDef index) =>
        PostgreSqlRenderer.Instance.Render(
            new CreateIndexStatement(table, index, IfNotExists: false)
        );

    public string Written(ColumnDef column) =>
        PostgreSqlRenderer.Instance.ColumnDefinition(column, tableKey: null);

    public IReadOnlyList<DatabaseChange> Having(
        ColumnDef column,
        TableRef table,
        IReadOnlyList<DatabaseChange> changes
    ) => [.. changes.Where(x => x is not AddColumn add || !IsOf(add, column, table))];

    public IReadOnlyList<IndexDef> IndexesKept(PhysicalTable table) =>
        IndexComparison.IndexesOf(table);

    public bool ConditionReads(IndexDef index, string column) =>
        IndexConditions.Reads(index, column, PostgreSqlRenderer.Instance);

    public bool ConditionReads(ConstraintDef constraint, string column) =>
        IndexConditions.Reads(constraint, column, PostgreSqlRenderer.Instance);

    public string? Written(PolicyDef policy) => PostgreSqlRenderer.PolicyComment(policy);

    public string? SettingOf(string name) => name;

    // A table or an index of one schema, or a column or a constraint of one table.
    public bool NamesClash(IReadOnlyList<PhysicalTable> tables)
    {
        var kept = tables.Select(x => x with { Constraints = ConstraintsKept(x) }).ToList();

        var relations = kept.Select(x => (x.Table.Schema, x.Table.Name))
            .Concat(
                kept.SelectMany(x =>
                    IndexComparison.IndexNamesOf(x).Select(name => (x.Table.Schema, name))
                )
            )
            .ToList();

        return relations.Distinct().Count() != relations.Count
            || kept.Any(x =>
                HasTwoKeys(x)
                || x.Columns.Select(c => c.Definition.Name).Distinct().Count() != x.Columns.Count
                || x.Constraints.Select(c => c.Name).Distinct().Count() != x.Constraints.Count
            );
    }

    public string NameInDatabase(TableRef table) => PostgreSqlRenderer.Instance.QualifyTable(table);

    public IDatabaseEvolution Begin(NamingConvention convention) =>
        new PostgreSqlEvolution(convention);

    public string Written(ResolvedView view) =>
        PostgreSqlRenderer.Instance.CreateView(
            view.Name,
            view.Columns,
            view.Statement,
            view.Binds,
            view.IsMaterialized
        );

    public IReadOnlyList<IndexDef> IndexesKept(ResolvedView view) =>
        view.IndexesIn(PostgreSqlRenderer.Instance);

    // PostgreSQL lets a view be when a column, a constraint or an index comes, and when a default changes. A key that goes
    // may be the one that a view groups by.
    public bool StandsInTheWay(ResolvedView view, DatabaseChange change) =>
        change switch
        {
            DropColumn or RenameColumn or ChangeColumnType => Reads(
                view,
                ((ColumnChange)change).Table
            ),
            DropConstraint or DropConstraintByName => Reads(view, ((ConstraintChange)change).Table),
            DropTable x => Reads(view, x.Table),
            CreateTable x => IsNamed(view, x.Table.Table.Schema, x.Table.Table.Name),
            MoveTable x => Reads(view, x.Table) || IsNamed(view, x.Schema, x.Table.Name),
            RenameTable x => Reads(view, x.Table) || IsNamed(view, x.Table.Schema, x.Name),
            RenameSchema x => IsIn(view, x.From),
            DropSchema x => IsIn(view, x.Schema),
            _ => false,
        };

    // Whether '@table' gives a name is nothing to the database.
    private static bool Reads(ResolvedView view, TableRef table) =>
        view.Tables.Any(x => x.Schema == table.Schema && x.Name == table.Name);

    // A table that takes the name of a view, which has another from then on.
    private static bool IsNamed(ResolvedView view, string? schema, string name) =>
        view.Name.Schema == schema && view.Name.Name == name;

    private static bool IsIn(ResolvedView view, string schema) =>
        view.Name.Schema == schema || view.Tables.Any(x => x.Schema == schema);

    // As two members that are each written '@primary', which the replay sees at the end of the file alone.
    private static bool HasTwoKeys(PhysicalTable table)
    {
        var declared = (table.Declared.TableConstraints ?? [])
            .Where(x => x.Kind == ConstraintIrKind.PrimaryKey)
            .ToList();

        var onColumns = table.Declared.Columns.Count(x =>
            x.PrimaryKey && !declared.Any(key => key.Columns.Contains(x.Name))
        );

        return declared.Count + onColumns > 1;
    }

    private static bool IsOf(AddColumn change, ColumnDef column, TableRef table) =>
        change.Table == table && change.Column == column.Name;
}
