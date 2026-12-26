using System.Collections.Generic;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>PostgreSQL renderer — supports the full prototype operation set (apply + dry-run).</summary>
internal sealed class PostgreSqlMigrationDdl : MigrationDdlRendererBase
{
    public override DialectId Dialect => DialectId.PostgreSql;

    private protected override ISqlDialectRenderer SchemaRenderer => PostgreSqlRenderer.Instance;

    protected override bool RendersCreateSchema => true;

    // PostgreSQL asks for the right to create schemas before it looks whether the schema exists, which a role that
    // only uses `public` does not have.
    protected override string CreateSchema(string schema) =>
        schema == "public"
            ? "DO $goodb$ BEGIN IF to_regnamespace('public') IS NULL THEN CREATE SCHEMA \"public\"; END IF; END $goodb$"
            : base.CreateSchema(schema);

    protected override bool DeclaresForeignKeysInTable => false;

    protected override string? RenderSetDefault(SetDefaultOperation set) =>
        $"ALTER TABLE {QualifyTable(QualifiedTableName.Of(set))} ALTER COLUMN {Quote(set.Column)} "
        + (
            set.Default is null ? "DROP DEFAULT" : "SET DEFAULT " + RenderColumnDefault(set.Default)
        );

    // As the generator's PostgreSqlRenderer: the snapshot names the empty array of a collection of values (037).
    protected override string RenderColumnDefault(string literal) =>
        literal == ColumnDefaults.EmptyArray ? "'{}'" : literal;

    protected override string ColumnTypeName(ColumnSnapshot column) =>
        column.ColumnType ?? base.ColumnTypeName(column);

    // A 'Uuid' in a text is written in lower case (044).
    protected override string ColumnDefaultOf(ColumnSnapshot column)
    {
        var written = base.ColumnDefaultOf(column);

        return column is { ColumnType: not null, DslType: "Uuid" }
            ? written.ToLowerInvariant()
            : written;
    }

    // As the generator's PostgreSqlRenderer.
    protected override string RenderGenerated(ColumnSnapshot column, ConstraintSnapshot? key) =>
        (column.PrimaryKey ? " PRIMARY KEY" : string.Empty) + " GENERATED ALWAYS AS IDENTITY";

    private protected override string QualifyTable(QualifiedTableName table) =>
        table.Schema is null ? Quote(table.Name) : Quote(table.Schema) + "." + Quote(table.Name);

    protected override string? AddIfAbsent(string table, string constraint, string addition) =>
        When("NOT EXISTS", table, constraint, addition);

    protected override string? RenderDropConstraint(DropConstraintOperation drop)
    {
        var table = QualifyTable(QualifiedTableName.Of(drop));

        if (drop.IsPrimaryKey)
        {
            return OnTheKey(
                table,
                "key IS NOT NULL",
                $"format('ALTER TABLE %s DROP CONSTRAINT %I', {Literal(table)}, key)"
            );
        }

        return drop.IsRepeatedUnique
            ? When(
                "EXISTS",
                table,
                drop.ConstraintName,
                base.RenderDropConstraint(drop)!,
                // One that a foreign key depends on stays: it cannot be dropped, and it takes nothing from the schema.
                " AND contype = 'u' AND NOT EXISTS (SELECT 1 FROM pg_constraint f WHERE f.contype = 'f' "
                    + "AND f.conindid = pg_constraint.conindid)"
            )
            : base.RenderDropConstraint(drop);
    }

    // A database that schema creation gave the shortened name has nothing under the old one. PostgreSQL cuts the old
    // name here as it did when it created the constraint. A key is found by what it is: an earlier version's unique
    // constraint over the same columns, or a database taken over by a baseline, may have given it another name.
    protected override string? RenderRenameConstraint(RenameConstraintOperation rename)
    {
        var table = QualifyTable(QualifiedTableName.Of(rename));

        if (rename.IsPrimaryKey)
        {
            return OnTheKey(
                table,
                $"key <> {Literal(rename.NewName)}::name",
                $"format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', {Literal(table)}, key, {Literal(rename.NewName)})"
            );
        }

        return When(
            "EXISTS",
            table,
            rename.ConstraintName,
            $"ALTER TABLE {table} RENAME CONSTRAINT {Quote(rename.ConstraintName)} TO {Quote(rename.NewName)}"
        );
    }

    protected override string RenderRegexConstraint(ConstraintSnapshot constraint) =>
        "CONSTRAINT "
        + Quote(constraint.Name)
        + " CHECK ("
        + Quote(constraint.Columns[0])
        + " ~ "
        + Literal(constraint.CheckSql ?? string.Empty)
        + ")";

    // Runs the statement, built with the name of the primary key in `key`, where the condition holds.
    private static string OnTheKey(string table, string condition, string statement) =>
        "DO $goodb$ DECLARE key name; BEGIN SELECT conname INTO key FROM pg_constraint WHERE conrelid = "
        + Literal(table)
        + "::regclass AND contype = 'p'; IF "
        + condition
        + " THEN EXECUTE "
        + statement
        + "; END IF; END $goodb$";

    private static string When(
        string test,
        string table,
        string constraint,
        string statement,
        string filter = ""
    ) =>
        $"DO $goodb$ BEGIN IF {test} (SELECT 1 FROM pg_constraint WHERE conname = "
        + Literal(constraint)
        + " AND conrelid = "
        + Literal(table)
        + "::regclass"
        + filter
        + ") THEN "
        + statement
        + "; END IF; END $goodb$";

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
