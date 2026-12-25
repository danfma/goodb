using System.Collections.Generic;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>
/// SQLite renderer for **dry-run preview** (prototype: apply is PostgreSQL-only). SQLite's
/// <c>ALTER TABLE</c> is limited — it cannot drop a constraint and (historically) drop-column support is
/// constrained — so those operations render as <see langword="null"/> (reported as unsupported-for-provider
/// rather than emitting invalid SQL). Schema is folded into the table name (no CREATE SCHEMA).
/// </summary>
internal sealed class SqliteMigrationDdl : MigrationDdlRendererBase
{
    private const string TimestampPattern =
        @"TIMESTAMP (?:WITH TIME ZONE )?'(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{6}|infinity)(?:\+00)?'";

    // How SQLite stores DateTime.MaxValue, which PostgreSQL holds as infinity.
    private const string LastMicrosecond = "9999-12-31 23:59:59.999999";

    public override DialectId Dialect => DialectId.Sqlite;

    protected override IReadOnlyDictionary<string, string> TypeMap => DdlTypeMap.Sqlite;

    protected override bool RendersCreateSchema => false;

    protected override bool DeclaresForeignKeysInTable => true;

    // As the generator's SqliteRenderer.TableName.
    protected override string QualifyTable(string? schema, string name, bool isNameExplicit) =>
        schema is null || isNameExplicit ? Quote(name) : Quote(schema + "." + name);

    protected override string? AddIfAbsent(string table, string constraint, string addition) =>
        null;

    // As the generator's SqliteRenderer: a date and time is stored without its type or offset.
    protected override string RenderConstraint(ConstraintSnapshot constraint) =>
        constraint.Kind == ConstraintSnapshotKind.Check
            ? Regex.Replace(base.RenderConstraint(constraint), TimestampPattern, BareText)
            : base.RenderConstraint(constraint);

    private static string BareText(Match timestamp)
    {
        var text = timestamp.Groups[1].Value;

        return "'" + (text == "infinity" ? LastMicrosecond : text) + "'";
    }

    public override string? Render(MigrationOperation operation) =>
        operation switch
        {
            // SQLite ALTER TABLE cannot drop a table-level constraint, and adding one after creation is
            // unsupported — report rather than emit invalid SQL.
            AddConstraintOperation => null,
            DropConstraintOperation => null,
            DropColumnOperation => null,
            _ => base.Render(operation),
        };
}
