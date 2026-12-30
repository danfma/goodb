using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>ORM032 for two foreign keys of one name in the schema that 'create' and 'status' read.</summary>
public sealed class DeclaredForeignKeyNameTests
{
    private const string Schema = """
        module app
        entity Student { id: Int @primary; serial: Int @unique }
        entity Booking { id: Int @primary; n: Int; a: Student by (id shared with n); b: Student by (serial shared with n) }
        """;

    [Test]
    public async Task The_schema_of_PostgreSQL_alone_is_refused()
    {
        var ids = Ids(TargetDatabase.PostgreSql);

        await Assert.That(ids).IsEquivalentTo(["ORM032"]);
    }

    // The tool does not know the providers, and SQLite alone takes both.
    [Test]
    public async Task The_schema_of_both_databases_is_left_to_the_build()
    {
        var ids = Ids(TargetDatabase.Every);

        await Assert.That(ids).IsEmpty();
    }

    private static List<string> Ids(TargetDatabase target) =>
        [
            .. DeclaredSchema
                .Read(
                    [new SchemaSource("schema/app.goql", Schema, "snake_case")],
                    NamingConvention.SnakeCase,
                    target
                )
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
