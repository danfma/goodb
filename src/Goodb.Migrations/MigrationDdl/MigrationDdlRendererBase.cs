using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>
/// Shared rendering for the prototype operation set. Column and constraint rendering mirror the
/// generator's build-time base renderer so migration DDL matches from-scratch DDL (SC-002). Dialect
/// specifics (type map, schema qualification, schema support) come from the abstract members.
/// </summary>
internal abstract class MigrationDdlRendererBase : IMigrationDdlRenderer
{
    public abstract DialectId Dialect { get; }

    protected abstract IReadOnlyDictionary<string, string> TypeMap { get; }

    /// <summary>Whether the dialect has a CREATE SCHEMA concept (false folds schema into the table name).</summary>
    protected abstract bool RendersCreateSchema { get; }

    /// <summary>
    /// Whether the dialect declares foreign keys in <c>CREATE TABLE</c> and cannot add one to a table that exists,
    /// nor drop one from it: its constraints go only with the table.
    /// </summary>
    protected abstract bool DeclaresForeignKeysInTable { get; }

    protected static string Quote(string identifier) => "\"" + identifier + "\"";

    protected abstract string QualifyTable(string? schema, string name, bool isNameExplicit);

    protected virtual string CreateSchema(string schema) =>
        $"CREATE SCHEMA IF NOT EXISTS {Quote(schema)}";

    /// <summary>
    /// Makes <paramref name="addition"/> run only when <paramref name="table"/> has no constraint of that name;
    /// <see langword="null"/> for a dialect that adds no constraint to a table that exists.
    /// </summary>
    protected abstract string? AddIfAbsent(string table, string constraint, string addition);

    protected virtual string? RenderDropConstraint(DropConstraintOperation drop) =>
        $"ALTER TABLE {QualifyTable(drop.Schema, drop.Table, drop.IsNameExplicit)} DROP CONSTRAINT {Quote(drop.ConstraintName)}";

    /// <summary><see langword="null"/> for a dialect that changes no default of a column that exists.</summary>
    protected virtual string? RenderSetDefault(SetDefaultOperation set) => null;

    /// <summary>Writes the default of a column, which the snapshot has as PostgreSQL reads it.</summary>
    protected virtual string RenderColumnDefault(string literal) => literal;

    /// <summary><see langword="null"/> for a dialect that renames no constraint.</summary>
    protected virtual string? RenderRenameConstraint(RenameConstraintOperation rename) => null;

    protected string TypeName(string dslType) =>
        TypeMap.TryGetValue(dslType, out var sql) ? sql : TypeMap["String"];

    public virtual string? Render(MigrationOperation operation) =>
        operation switch
        {
            CreateSchemaOperation op => RendersCreateSchema ? CreateSchema(op.Schema) : null,
            CreateTableOperation op => RenderCreateTable(op.Table),
            DropTableOperation op =>
                $"DROP TABLE {QualifyTable(op.Schema, op.Name, op.IsNameExplicit)}",
            AddColumnOperation op =>
                $"ALTER TABLE {QualifyTable(op.Schema, op.Table, op.IsNameExplicit)} ADD COLUMN {RenderColumn(op.Column, key: null)}",
            AddConstraintOperation op => RenderAddConstraint(op),
            DropColumnOperation op =>
                $"ALTER TABLE {QualifyTable(op.Schema, op.Table, op.IsNameExplicit)} DROP COLUMN {Quote(op.Column)}",
            DropConstraintOperation op => RenderDropConstraint(op),
            RenameConstraintOperation op => RenderRenameConstraint(op),
            SetDefaultOperation op => RenderSetDefault(op),
            _ => null,
        };

    public IReadOnlyList<MigrationStatement> RenderAll(IReadOnlyList<MigrationOperation> operations)
    {
        var statements = new List<MigrationStatement>();
        var foreignKeys = new List<MigrationStatement>();

        var droppedTables = new HashSet<(string?, string)>(
            operations.OfType<DropTableOperation>().Select(x => (x.Schema, x.Name))
        );

        foreach (var operation in operations)
        {
            switch (operation)
            {
                case AddConstraintOperation { Constraint.References: not null } add
                    when !DeclaresForeignKeysInTable:
                    foreignKeys.Add(
                        ForeignKeyStatement(
                            Render(add),
                            add,
                            QualifyTable(add.Schema, add.Table, add.IsNameExplicit),
                            add.Constraint
                        )
                    );

                    break;
                // Where a constraint cannot be dropped by itself, it goes with its table.
                case DropConstraintOperation drop
                    when DeclaresForeignKeysInTable
                        && droppedTables.Contains((drop.Schema, drop.Table)):
                    break;
                case CreateTableOperation create when !DeclaresForeignKeysInTable:
                    statements.Add(new MigrationStatement(Render(create), create));
                    foreignKeys.AddRange(ForeignKeysOfCreated(create));

                    break;
                default:
                    statements.Add(new MigrationStatement(Render(operation), operation));

                    break;
            }
        }

        statements.AddRange(foreignKeys);

        return statements;
    }

    // As CREATE TABLE IF NOT EXISTS accepts a table that is there, its foreign keys may be there too.
    private IEnumerable<MigrationStatement> ForeignKeysOfCreated(CreateTableOperation create)
    {
        var table = create.Table;

        return table
            .Constraints.Where(x => x.References is not null)
            .Select(x =>
            {
                // A dialect that comes here adds constraints, so it renders this one.
                var add = Render(
                    new AddConstraintOperation(table.Schema, table.Name, x)
                    {
                        IsNameExplicit = table.IsNameExplicit,
                    }
                )!;

                var guarded = AddIfAbsent(
                    QualifyTable(table.Schema, table.Name, table.IsNameExplicit),
                    x.Name,
                    add
                );

                return ForeignKeyStatement(
                    guarded,
                    create,
                    QualifyTable(table.Schema, table.Name, table.IsNameExplicit),
                    x
                );
            });
    }

    private string? RenderAddConstraint(AddConstraintOperation add)
    {
        var table = QualifyTable(add.Schema, add.Table, add.IsNameExplicit);
        var addition = $"ALTER TABLE {table} ADD {RenderConstraint(add.Constraint)}";

        return add.IsRepeatedUnique ? AddIfAbsent(table, add.Constraint.Name, addition) : addition;
    }

    private MigrationStatement ForeignKeyStatement(
        string? sql,
        MigrationOperation operation,
        string table,
        ConstraintSnapshot constraint
    )
    {
        var references = constraint.References!;

        var addition = new ForeignKeyAddition(
            table,
            constraint.Columns[0],
            constraint.Name,
            QualifyTable(references.Schema, references.Table, references.IsNameExplicit),
            references.Column
        );

        return new MigrationStatement(sql, operation, addition);
    }

    protected string RenderCreateTable(TableSnapshot table)
    {
        var parts = new List<string>(table.Columns.Count + table.Constraints.Count);
        var key = table.Constraints.FirstOrDefault(x =>
            x.Kind == ConstraintSnapshotKind.PrimaryKey
        );

        foreach (var c in table.Columns)
        {
            parts.Add(RenderColumn(c, key));
        }

        var declared = table.Constraints.Where(x =>
            (x.References is null || DeclaresForeignKeysInTable) && !IsDeclaredByColumn(x, table)
        );

        // A constraint the dialect cannot enforce renders to nothing.
        parts.AddRange(declared.Select(RenderConstraint).Where(x => x.Length > 0));

        return $"CREATE TABLE IF NOT EXISTS {QualifyTable(table.Schema, table.Name, table.IsNameExplicit)} ({string.Join(", ", parts)})";
    }

    /// <summary>
    /// What follows the type of a column that the database fills: its own numbering, and its key when the column
    /// declares it. <paramref name="key"/> is the key that the table declares as a constraint, if it does.
    /// </summary>
    protected abstract string RenderGenerated(ColumnSnapshot column, ConstraintSnapshot? key);

    /// <summary>Whether a dialect writes the constraint on a column instead of on the table.</summary>
    protected virtual bool IsDeclaredByColumn(ConstraintSnapshot constraint, TableSnapshot table) =>
        false;

    protected string RenderColumn(ColumnSnapshot c, ConstraintSnapshot? key)
    {
        var sql = $"{Quote(c.Name)} {TypeName(c.DslType)}";
        if (c.NotNull)
        {
            sql += " NOT NULL";
        }

        sql +=
            c.IsGenerated ? RenderGenerated(c, key)
            : c.PrimaryKey ? " PRIMARY KEY"
            : string.Empty;

        if (c.Default is not null)
        {
            sql += " DEFAULT " + RenderColumnDefault(c.Default);
        }

        return sql;
    }

    protected virtual string RenderConstraint(ConstraintSnapshot c)
    {
        var prefix = "CONSTRAINT " + Quote(c.Name) + " ";

        return c.Kind switch
        {
            ConstraintSnapshotKind.PrimaryKey => prefix
                + "PRIMARY KEY ("
                + ColumnList(c.Columns)
                + ")",
            ConstraintSnapshotKind.Unique => prefix + "UNIQUE (" + ColumnList(c.Columns) + ")",
            ConstraintSnapshotKind.Check => prefix + "CHECK (" + c.CheckSql + ")",
            ConstraintSnapshotKind.Regex => RenderRegexConstraint(c),
            ConstraintSnapshotKind.ForeignKey => prefix
                + "FOREIGN KEY ("
                + ColumnList(c.Columns)
                + ") REFERENCES "
                + QualifyTable(
                    c.References!.Schema,
                    c.References.Table,
                    c.References.IsNameExplicit
                )
                + " ("
                + Quote(c.References.Column)
                + ")",
            _ => prefix,
        };
    }

    /// <summary>Empty for a dialect without a regular expression operator, as the generator's renderers.</summary>
    protected virtual string RenderRegexConstraint(ConstraintSnapshot constraint) => string.Empty;

    private static string ColumnList(IReadOnlyList<string> columns) =>
        string.Join(", ", columns.Select(Quote));
}
