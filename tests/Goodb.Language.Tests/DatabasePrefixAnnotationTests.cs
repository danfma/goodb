using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// '@database::name' parses wherever an annotation does. No annotation takes a database yet.
public sealed class DatabasePrefixAnnotationTests
{
    [Test]
    [Arguments(
        "module d; entity E { id: Int @postgres::primary; }",
        "module d; entity E { id: Int @primary; }"
    )]
    [Arguments(
        "module d; entity E { @sqlite::primary id: Int; }",
        "module d; entity E { @primary id: Int; }"
    )]
    [Arguments(
        "module d; @postgres::table(\"t\") entity E { id: Int @primary; }",
        "module d; @table(\"t\") entity E { id: Int @primary; }"
    )]
    [Arguments(
        "module d @sqlite::schema(\"s\"); entity E { id: Int @primary; }",
        "module d @schema(\"s\"); entity E { id: Int @primary; }"
    )]
    [Arguments(
        "module d; scalar S extending Int @postgres::min(0); entity E { id: Int @primary; s: S; }",
        "module d; scalar S extending Int @min(0); entity E { id: Int @primary; s: S; }"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; at: DateTime @postgres::default(now()) }",
        "module d; entity E { id: Int @primary; at: DateTime @default(now()) }"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; tags: Set<String> @sqlite::column(\"t\"); }",
        "module d; entity E { id: Int @primary; tags: Set<String> @column(\"t\"); }"
    )]
    public async Task Refuses_the_database_of_an_annotation_of_the_model(
        string prefixed,
        string plain
    )
    {
        var schema = Read(prefixed);
        var expected = Read(plain);

        await Assert.That(Ids(schema.Diagnostics)).IsEqualTo(Ids(expected.Diagnostics) + "ORM381");
        await Assert.That(ModelText.Of(schema.Entities)).IsEqualTo(ModelText.Of(expected.Entities));
        await Assert.That(schema.ModuleSchema).IsEqualTo(expected.ModuleSchema);
    }

    [Test]
    public async Task Says_that_the_annotation_concerns_the_model()
    {
        var schema = Read("module d; entity E { id: Int @postgres::primary; }");

        await Assert
            .That(schema.Diagnostics.Single().Message)
            .IsEqualTo(
                "'@primary' concerns the model and not one database, so it takes no prefix; write '@primary'"
            );
    }

    [Test]
    public async Task Lists_the_databases_there_are()
    {
        var schema = Read("module d; entity E { id: Int @mysql::primary; }");

        await Assert.That(Ids(schema.Diagnostics)).IsEqualTo("ORM380");

        await Assert
            .That(schema.Diagnostics.Single().Message)
            .IsEqualTo("Unknown database 'mysql'; the databases are 'postgres' and 'sqlite'");
    }

    [Test]
    [Arguments("audit")]
    [Arguments("order_by")]
    public async Task Lists_the_annotations_there_are(string name)
    {
        var schema = Read($"module d; @postgres::{name} entity E {{ id: Int @primary; }}");

        await Assert.That(Ids(schema.Diagnostics)).IsEqualTo("ORM382");

        await Assert
            .That(schema.Diagnostics.Single().Message)
            .IsEqualTo(
                $"Unknown annotation '@postgres::{name}'; the annotations are '@check', '@checked_at', '@column', "
                    + "'@column_type', '@concurrency', '@csharp', '@default', '@foreign_key', '@generated', '@index', '@length', '@materialized', '@max', '@max_exclusive', "
                    + "'@max_length', '@min', '@min_exclusive', '@min_length', '@no_overlap', '@one_of', '@policy', '@primary', "
                    + "'@pure', '@range', '@regex', '@schema', '@setting', '@stored', '@table', '@unique', '@when_deleted'"
            );
    }

    [Test]
    [Arguments("create module m @postgres::schema(\"s\");")]
    [Arguments("alter module m @postgres::schema(\"s\");")]
    [Arguments("alter module m { remove @postgres::schema; }")]
    [Arguments("create @postgres::table(\"t\") entity A { id: Int @primary; }")]
    [Arguments("create entity A { id: Int @postgres::primary; }")]
    [Arguments("alter entity A { add postgres::unique(a); }")]
    [Arguments("alter entity A { add x: Int @sqlite::unique; }")]
    [Arguments("alter entity A { remove postgres::unique(a); }")]
    [Arguments("alter entity A { remove @postgres::table; }")]
    public async Task Refuses_it_in_a_migration_as_in_a_schema(string text)
    {
        var file = MigrationParser.Parse("migrations/0001_test.goml", text);

        var plain = MigrationParser.Parse(
            "migrations/0001_test.goml",
            text.Replace("postgres::", "").Replace("sqlite::", "")
        );

        await Assert.That(Ids(file.Diagnostics)).IsEqualTo("ORM381");
        await Assert.That(ModelText.Of(file.Statements)).IsEqualTo(ModelText.Of(plain.Statements));
    }

    [Test]
    [Arguments("module d; entity E { id: Int @postgres::; }")]
    public async Task Asks_for_the_name_after_the_database(string text)
    {
        var schema = Read(text);

        await Assert.That(Ids(schema.Diagnostics)).Contains("ORM001");
    }

    // What is still being written takes nothing of the member below it.
    [Test]
    public async Task Leaves_the_next_line_alone_when_the_name_is_missing()
    {
        var schema = Read(
            "module d; entity E {\n  id: Int @primary @postgres::\n  name: String;\n}"
        );

        var members = schema.Entities.Single().Properties.Select(x => x.Name);

        await Assert.That(Ids(schema.Diagnostics)).DoesNotContain("ORM382");
        await Assert.That(string.Join(" ", members)).Contains("name");
    }

    [Test]
    [Arguments("alter entity A { add @postgres::nothing(a); }")]
    [Arguments("alter entity A { remove @postgres::nothing(a); }")]
    [Arguments("alter module m { remove @postgres::nothing; }")]
    public async Task Says_once_that_a_change_names_no_annotation(string text)
    {
        var file = MigrationParser.Parse("migrations/0001_test.goml", text);

        await Assert.That(Ids(file.Diagnostics)).IsEqualTo("ORM382");
    }

    [Test]
    public async Task Reserves_no_word_of_a_database_in_a_schema()
    {
        var schema = Read(
            "module postgres; entity sqlite { id: Int @primary; postgres: String; sql: String; } "
                + "entity sql { id: Int @primary; sqlite: Int; } entity postgres { id: Int @primary; }"
        );

        await Assert.That(Ids(schema.Diagnostics)).IsEqualTo("");
    }

    private static SchemaModel Read(string text) =>
        SchemaReader.Read("schema.goql", text, NamingConvention.SnakeCase);

    private static string Ids(System.Collections.Generic.IEnumerable<DiagnosticInfo> diagnostics) =>
        string.Concat(diagnostics.Select(x => x.Descriptor.Id).Order());
}
