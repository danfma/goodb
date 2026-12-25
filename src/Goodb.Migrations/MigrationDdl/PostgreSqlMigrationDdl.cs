using System.Collections.Generic;
using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>PostgreSQL renderer — supports the full prototype operation set (apply + dry-run).</summary>
internal sealed class PostgreSqlMigrationDdl : MigrationDdlRendererBase
{
    public override DialectId Dialect => DialectId.PostgreSql;

    protected override IReadOnlyDictionary<string, string> TypeMap => DdlTypeMap.PostgreSql;

    protected override bool RendersCreateSchema => true;

    protected override bool DeclaresForeignKeysInTable => false;

    protected override string QualifyTable(string? schema, string name, bool isNameExplicit) =>
        schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);

    protected override string? AddIfAbsent(string table, string constraint, string addition) =>
        "DO $goodb$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = "
        + Literal(constraint)
        + " AND conrelid = "
        + Literal(table)
        + "::regclass) THEN "
        + addition
        + "; END IF; END $goodb$";

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
