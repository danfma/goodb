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

    private const string OneKeyTwice = """
        module app
        entity Student { id: Int @primary }
        entity Booking { id: Int @primary; n: Int; a: Student by (id shared with n); b: Student by (id shared with n) }
        """;

    [Test]
    [Arguments("PostgreSql")]
    [Arguments("PostgreSql;Sqlite")]
    public async Task A_schema_that_runs_on_PostgreSQL_is_refused(string databases)
    {
        var ids = Ids(databases);

        await Assert.That(ids).IsEquivalentTo(["ORM032"]);
    }

    // SQLite takes both.
    [Test]
    [Arguments(Schema)]
    [Arguments(OneKeyTwice)]
    public async Task The_schema_of_SQLite_alone_is_not(string schema)
    {
        var ids = Ids("Sqlite", schema);

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("PostgreSql")]
    [Arguments("PostgreSql;Sqlite")]
    public async Task One_key_twice_in_a_schema_that_runs_on_PostgreSQL_is_refused(string databases)
    {
        var ids = Ids(databases, OneKeyTwice);

        await Assert.That(ids).IsEquivalentTo(["ORM032"]);
    }

    private static List<string> Ids(string databases, string schema = Schema) =>
        [
            .. DeclaredSchema
                .Read(
                    [new SchemaSource("schema/app.goql", schema, "snake_case")],
                    NamingConvention.SnakeCase,
                    TargetDatabases.Parse(databases, former: null).Database
                )
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
