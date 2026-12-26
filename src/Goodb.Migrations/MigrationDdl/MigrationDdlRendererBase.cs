using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>
/// Shared rendering for the prototype operation set. Column and constraint rendering mirror the
/// generator's build-time base renderer so migration DDL matches from-scratch DDL (SC-002). Dialect
/// specifics (type map, schema qualification, schema support) come from the abstract members.
/// </summary>
internal abstract class MigrationDdlRendererBase : IMigrationDdlRenderer
{
    public abstract DialectId Dialect { get; }

    /// <summary>The generator's renderer of the dialect, which has the SQL name of each type.</summary>
    private protected abstract ISqlDialectRenderer SchemaRenderer { get; }

    /// <summary>Whether the dialect has a CREATE SCHEMA concept (false folds schema into the table name).</summary>
    protected abstract bool RendersCreateSchema { get; }

    /// <summary>
    /// Whether the dialect declares foreign keys in <c>CREATE TABLE</c> and cannot add one to a table that exists,
    /// nor drop one from it: its constraints go only with the table.
    /// </summary>
    protected abstract bool DeclaresForeignKeysInTable { get; }

    protected static string Quote(string identifier) => "\"" + identifier + "\"";

    private protected abstract string QualifyTable(QualifiedTableName table);

    protected virtual string CreateSchema(string schema) =>
        $"CREATE SCHEMA IF NOT EXISTS {Quote(schema)}";

    /// <summary>
    /// Makes <paramref name="addition"/> run only when <paramref name="table"/> has no constraint of that name;
    /// <see langword="null"/> for a dialect that adds no constraint to a table that exists.
    /// </summary>
    protected abstract string? AddIfAbsent(string table, string constraint, string addition);

    protected virtual string? RenderDropConstraint(DropConstraintOperation drop) =>
        $"ALTER TABLE {QualifyTable(QualifiedTableName.Of(drop))} DROP CONSTRAINT {Quote(drop.ConstraintName)}";

    /// <summary><see langword="null"/> for a dialect that changes no default of a column that exists.</summary>
    protected virtual string? RenderSetDefault(SetDefaultOperation set) => null;

    /// <summary>Writes the default of a column, which the snapshot has as PostgreSQL reads it.</summary>
    protected virtual string RenderColumnDefault(string literal) => literal;

    /// <summary><see langword="null"/> for a dialect that renames no constraint.</summary>
    protected virtual string? RenderRenameConstraint(RenameConstraintOperation rename) => null;

    public virtual string? Render(MigrationOperation operation) =>
        operation switch
        {
            CreateSchemaOperation op => RendersCreateSchema ? CreateSchema(op.Schema) : null,
            CreateTableOperation op => RenderCreateTable(op.Table),
            DropTableOperation op => $"DROP TABLE {QualifyTable(QualifiedTableName.Of(op))}",
            AddColumnOperation op =>
                $"ALTER TABLE {QualifyTable(QualifiedTableName.Of(op))} ADD COLUMN {RenderColumn(op.Column, key: null)}",
            AddConstraintOperation op => RenderAddConstraint(op),
            DropColumnOperation op =>
                $"ALTER TABLE {QualifyTable(QualifiedTableName.Of(op))} DROP COLUMN {Quote(op.Column)}",
            DropConstraintOperation op => RenderDropConstraint(op),
            RenameConstraintOperation op => RenderRenameConstraint(op),
            SetDefaultOperation op => RenderSetDefault(op),
            _ => null,
        };

    public IReadOnlyList<MigrationStatement> RenderAll(IReadOnlyList<MigrationOperation> operations)
    {
        var statements = new List<MigrationStatement>();
        var foreignKeys = new List<MigrationStatement>();

        var droppedTables = new HashSet<(string, string)>(
            operations.OfType<DropTableOperation>().Select(x => QualifiedTableName.Of(x).Identity)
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
                            QualifyTable(QualifiedTableName.Of(add)),
                            add.Constraint
                        )
                    );

                    break;
                // Where a constraint cannot be dropped by itself, it goes with its table.
                case DropConstraintOperation drop
                    when DeclaresForeignKeysInTable
                        && droppedTables.Contains(QualifiedTableName.Of(drop).Identity):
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
        var name = QualifiedTableName.Of(table);
        var qualified = QualifyTable(name);

        return table
            .Constraints.Where(x => x.References is not null)
            .Select(x =>
            {
                // A dialect that comes here adds constraints, so it renders this one.
                var add = Render(
                    new AddConstraintOperation(name.Schema, name.Name, x)
                    {
                        IsNameExplicit = name.IsExplicit,
                    }
                )!;

                var guarded = AddIfAbsent(qualified, x.Name, add);

                return ForeignKeyStatement(guarded, create, qualified, x);
            });
    }

    private string? RenderAddConstraint(AddConstraintOperation add)
    {
        var table = QualifyTable(QualifiedTableName.Of(add));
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
            constraint.Columns,
            constraint.Name,
            QualifyTable(QualifiedTableName.Of(references)),
            references.Columns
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

        return $"CREATE TABLE IF NOT EXISTS {QualifyTable(QualifiedTableName.Of(table))} ({string.Join(", ", parts)})";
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
        var sql = $"{Quote(c.Name)} {ColumnTypeName(c)}";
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
            sql += " DEFAULT " + ColumnDefaultOf(c);
        }

        return sql;
    }

    /// <summary>The default that a column is created with.</summary>
    protected virtual string ColumnDefaultOf(ColumnSnapshot column) =>
        RenderColumnDefault(column.Default!);

    protected virtual string ColumnTypeName(ColumnSnapshot column) =>
        SchemaRenderer.TypeName(column.DslType);

    protected virtual string RenderConstraint(ConstraintSnapshot c)
    {
        var prefix = "CONSTRAINT " + Quote(c.Name) + " ";

        return c.Kind switch
        {
            ConstraintSnapshotKind.PrimaryKey => prefix
                + KeyClauses.PrimaryKey(c.Columns.Select(Quote)),
            ConstraintSnapshotKind.Unique => prefix + KeyClauses.Unique(c.Columns.Select(Quote)),
            ConstraintSnapshotKind.Check => prefix + "CHECK (" + c.CheckSql + ")",
            ConstraintSnapshotKind.Regex => RenderRegexConstraint(c),
            ConstraintSnapshotKind.ForeignKey => prefix
                + KeyClauses.ForeignKey(
                    c.Columns.Select(Quote),
                    QualifyTable(QualifiedTableName.Of(c.References!)),
                    c.References!.Columns.Select(Quote)
                ),
            _ => prefix,
        };
    }

    /// <summary>Empty for a dialect without a regular expression operator, as the generator's renderers.</summary>
    protected virtual string RenderRegexConstraint(ConstraintSnapshot constraint) => string.Empty;
}
