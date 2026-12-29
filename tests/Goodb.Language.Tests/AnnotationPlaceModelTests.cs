using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// 038: an annotation in the old place is applied all the same.
public sealed class AnnotationPlaceModelTests
{
    [Test]
    [Arguments(
        "module d; entity E { @primary @generated id: Long; }",
        "module d; entity E { id: Long @primary @generated; }"
    )]
    [Arguments(
        "module d; entity E { @primary id: Int; @unique name: String @max_length(3); }",
        "module d; entity E { id: Int @primary; name: String @unique @max_length(3); }"
    )]
    [Arguments(
        "module d; @min(0) @max(9) scalar S extending Int; entity E { @primary id: Int; s: S; }",
        "module d; scalar S extending Int @min(0) @max(9); entity E { id: Int @primary; s: S; }"
    )]
    [Arguments(
        "@schema(\"vendas\") module d; entity E { @primary id: Int; }",
        "module d @schema(\"vendas\"); entity E { id: Int @primary; }"
    )]
    [Arguments(
        "module d; entity U { @primary id: Int; } entity E { @primary id: Int; @column(\"c\") owner: U; }",
        "module d; entity U { id: Int @primary; } entity E { id: Int @primary; owner: U @column(\"c\"); }"
    )]
    [Arguments(
        "module d; entity E @table(\"t\") { id: Int @primary; }",
        "module d; @table(\"t\") entity E { id: Int @primary; }"
    )]
    public async Task Reads_one_schema_from_either_place(string old, string written)
    {
        await Assert.That(Schema(old)).IsEqualTo(Schema(written));
    }

    [Test]
    [Arguments(
        "create @schema(\"public\") module sales;",
        "create module sales @schema(\"public\");"
    )]
    [Arguments(
        "create entity C { @primary @generated id: Int; }",
        "create entity C { id: Int @primary @generated; }"
    )]
    [Arguments(
        "alter entity C { add @column(\"cel\") mobile: String = \"none\"; }",
        "alter entity C { add mobile: String @column(\"cel\") = \"none\"; }"
    )]
    [Arguments(
        "alter entity C { add mobile: String = \"none\" @column(\"cel\"); }",
        "alter entity C { add mobile: String @column(\"cel\") = \"none\"; }"
    )]
    [Arguments("alter entity E @table(\"t\");", "alter @table(\"t\") entity E;")]
    public async Task Reads_one_migration_from_either_place(string old, string written)
    {
        await Assert.That(Migration(old)).IsEqualTo(Migration(written));
    }

    private static string Schema(string text)
    {
        var schema = SchemaReader.Read("schema.goql", text, NamingConvention.SnakeCase);

        return ModelText.Of(schema.Entities) + schema.ModuleSchema;
    }

    private static string Migration(string text) =>
        ModelText.Of(MigrationParser.Parse("migrations/0001_test.goml", text).Statements);
}
