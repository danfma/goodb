using System.Collections.Generic;
using Dormant.Abstractions.Providers;

namespace Dormant.Migrations.MigrationDdl;

/// <summary>PostgreSQL renderer — supports the full prototype operation set (apply + dry-run).</summary>
internal sealed class PostgreSqlMigrationDdl : MigrationDdlRendererBase
{
    public override DialectId Dialect => DialectId.PostgreSql;

    protected override IReadOnlyDictionary<string, string> TypeMap => DdlTypeMap.PostgreSql;

    protected override bool RendersCreateSchema => true;

    protected override string QualifyTable(string? schema, string name) =>
        schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);
}
