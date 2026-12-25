using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 027: how a migration creates a schema.</summary>
public sealed class SchemaNameMigrationTests
{
    [Test]
    [Arguments("legacy", "CREATE SCHEMA IF NOT EXISTS \"legacy\"")]
    [Arguments("Public", "CREATE SCHEMA IF NOT EXISTS \"Public\"")]
    [Arguments(
        "public",
        "DO $goodb$ BEGIN IF to_regnamespace('public') IS NULL THEN CREATE SCHEMA \"public\"; END IF; END $goodb$"
    )]
    public async Task Only_public_is_looked_for_before_it_is_created(string schema, string sql)
    {
        var renderer = MigrationDdlRenderers.For(DialectId.PostgreSql);

        await Assert.That(renderer.Render(new CreateSchemaOperation(schema))).IsEqualTo(sql);
    }
}
