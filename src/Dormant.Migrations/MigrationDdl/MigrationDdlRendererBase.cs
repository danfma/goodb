using System.Collections.Generic;
using System.Linq;
using Dormant.Abstractions.Migrations;
using Dormant.Abstractions.Providers;

namespace Dormant.Migrations.MigrationDdl;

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

    protected static string Quote(string identifier) => "\"" + identifier + "\"";

    protected abstract string QualifyTable(string? schema, string name);

    protected string TypeName(string dslType) =>
        TypeMap.TryGetValue(dslType, out var sql) ? sql : TypeMap["String"];

    public virtual string? Render(MigrationOperation operation) =>
        operation switch
        {
            CreateSchemaOperation op => RendersCreateSchema
                ? $"CREATE SCHEMA IF NOT EXISTS {Quote(op.Schema)}"
                : null,
            CreateTableOperation op => RenderCreateTable(op.Table),
            DropTableOperation op => $"DROP TABLE {QualifyTable(op.Schema, op.Name)}",
            AddColumnOperation op =>
                $"ALTER TABLE {QualifyTable(op.Schema, op.Table)} ADD COLUMN {RenderColumn(op.Column)}",
            AddConstraintOperation op =>
                $"ALTER TABLE {QualifyTable(op.Schema, op.Table)} ADD {RenderConstraint(op.Constraint)}",
            DropColumnOperation op =>
                $"ALTER TABLE {QualifyTable(op.Schema, op.Table)} DROP COLUMN {Quote(op.Column)}",
            DropConstraintOperation op =>
                $"ALTER TABLE {QualifyTable(op.Schema, op.Table)} DROP CONSTRAINT {Quote(op.ConstraintName)}",
            _ => null,
        };

    protected string RenderCreateTable(TableSnapshot table)
    {
        var parts = new List<string>(table.Columns.Count + table.Constraints.Count);
        foreach (var c in table.Columns)
        {
            parts.Add(RenderColumn(c));
        }

        foreach (var c in table.Constraints)
        {
            parts.Add(RenderConstraint(c));
        }

        return $"CREATE TABLE IF NOT EXISTS {QualifyTable(table.Schema, table.Name)} ({string.Join(", ", parts)})";
    }

    protected string RenderColumn(ColumnSnapshot c)
    {
        var sql = $"{Quote(c.Name)} {TypeName(c.DslType)}";
        if (c.NotNull)
        {
            sql += " NOT NULL";
        }

        if (c.PrimaryKey)
        {
            sql += " PRIMARY KEY";
        }

        if (c.Default is not null)
        {
            sql += " DEFAULT " + c.Default;
        }

        return sql;
    }

    protected static string RenderConstraint(ConstraintSnapshot c)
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
            _ => prefix,
        };
    }

    private static string ColumnList(IReadOnlyList<string> columns) =>
        string.Join(", ", columns.Select(Quote));
}
