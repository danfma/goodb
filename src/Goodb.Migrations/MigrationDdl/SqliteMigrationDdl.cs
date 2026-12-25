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
        @"TIMESTAMP (?:WITH TIME ZONE )?'(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{6})(?:\+00)?'";

    // As the generator's SqliteRenderer: a whole number compared as a Decimal or a Float, and string literals left alone.
    private const string ComparedWholePattern =
        @"('(?:[^']|'')*')|CAST\((""[^""]*"") AS (numeric|real)\)";

    public override DialectId Dialect => DialectId.Sqlite;

    protected override IReadOnlyDictionary<string, string> TypeMap => DdlTypeMap.Sqlite;

    protected override bool RendersCreateSchema => false;

    protected override string QualifyTable(string? schema, string name) =>
        schema is null ? Quote(name) : Quote(schema + "_" + name);

    // As the generator's SqliteRenderer: a date and time is stored without its type or offset.
    protected override string RenderConstraint(ConstraintSnapshot constraint) =>
        constraint.Kind == ConstraintSnapshotKind.Check
            ? ForSqlite(base.RenderConstraint(constraint))
            : base.RenderConstraint(constraint);

    private static string ForSqlite(string check) =>
        Regex.Replace(
            Regex.Replace(check, TimestampPattern, "'$1'"),
            ComparedWholePattern,
            x =>
                x.Groups[1].Success ? x.Value
                : x.Groups[3].Value == "real" ? "goodb_single(" + x.Groups[2].Value + ")"
                : "CAST(" + x.Groups[2].Value + " AS TEXT) COLLATE goodb_decimal"
        );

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
