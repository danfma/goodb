using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

// 038: the annotations of a member and of a module stand after its type and its name.
public sealed class MigrationAnnotationPlaceTests
{
    [Test]
    [Arguments("create module sales @schema(\"public\");")]
    [Arguments("alter module sales @schema(\"shop\");")]
    [Arguments("create entity Customer { id: Int @primary; }")]
    [Arguments(
        "alter @table(\"tb_customer\") entity Customer { add mobile: String @column(\"cel\") = \"none\"; add @unique(mobile); }"
    )]
    [Arguments("alter entity E { alter a: Int @unique; restore b: Int @column(\"c\") = 1; }")]
    [Arguments(
        "alter entity E { add tags: Set<String> @column(\"etiquetas\"); alter titles: Map<String, String> @column(\"nomes\"); }"
    )]
    public async Task Takes_the_annotations_in_their_place(string text)
    {
        var file = ParsedMigrations.Parse(text);

        await Assert.That(ParsedMigrations.Messages(file)).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments(
        "create @schema(\"public\") module sales;",
        "create module sales @schema(\"public\");",
        "an annotation before 'module' was removed; write 'create module sales @schema(\"public\");'"
    )]
    [Arguments(
        "alter @schema(\"shop\") module sales;",
        "alter module sales @schema(\"shop\");",
        "an annotation before 'module' was removed; write 'alter module sales @schema(\"shop\");'"
    )]
    [Arguments(
        "create entity C { @primary @generated id: Int; }",
        "create entity C { id: Int @primary @generated; }",
        "an annotation before a member was removed; write 'id: Int @primary @generated;'"
    )]
    [Arguments(
        "alter entity C { add @column(\"cel\") mobile: String = \"none\"; }",
        "alter entity C { add mobile: String @column(\"cel\") = \"none\"; }",
        "an annotation before a member was removed; write 'mobile: String @column(\"cel\") = \"none\";'"
    )]
    [Arguments(
        "alter entity C { alter @unique @column(\"x\") a: Int? @max(9); }",
        "alter entity C { alter a: Int? @unique @column(\"x\") @max(9); }",
        "an annotation before a member was removed; write 'a: Int? @unique @column(\"x\") @max(9);'"
    )]
    [Arguments(
        "alter entity C { add @column(\"etiquetas\") tags: Set<String>; }",
        "alter entity C { add tags: Set<String> @column(\"etiquetas\"); }",
        "an annotation before a member was removed; write 'tags: Set<String> @column(\"etiquetas\");'"
    )]
    public async Task Tells_the_old_place_once_and_reads_what_it_says(
        string old,
        string written,
        string message
    )
    {
        var file = ParsedMigrations.Parse(old);
        var expected = ParsedMigrations.Parse(written);

        await Assert.That(ParsedMigrations.Messages(file)).IsEqualTo(message);
        await Assert.That(file.Diagnostics[0].Descriptor.Id).IsEqualTo("ORM105");
        await Assert.That(file.Statements.Count).IsEqualTo(expected.Statements.Count);
    }

    // The new text would be refused for the same reason as the old one.
    [Test]
    public async Task Suggests_no_text_that_would_be_refused()
    {
        var file = ParsedMigrations.Parse(
            "create entity E { id: Int @primary; @column(\"a\") @column(\"b\") o: String; }"
        );

        var removed = file.Diagnostics.Single(x => x.Descriptor.Id == "ORM105");

        await Assert.That(removed.Message).DoesNotContain("'o: String @column");
        await Assert.That(removed.Message).Contains("once what else is wrong");
    }

    [Test]
    [Arguments(
        "create entity E @table(\"t\") { id: Int @primary; }",
        "'@table' goes before 'entity E', not after its name"
    )]
    [Arguments(
        "alter entity E @table(\"t\");",
        "'@table' goes before 'entity E', not after its name"
    )]
    public async Task Refuses_an_annotation_after_the_name_of_an_entity(string text, string message)
    {
        var file = ParsedMigrations.Parse(text);

        await Assert.That(ParsedMigrations.Messages(file)).IsEqualTo(message);
        await Assert.That(file.Diagnostics[0].Descriptor.Id).IsEqualTo("ORM036");
    }

    [Test]
    public async Task Says_that_the_annotations_go_before_the_value()
    {
        var file = ParsedMigrations.Parse("alter entity E { add a: Int = 1 @column(\"c\"); }");

        await Assert
            .That(ParsedMigrations.Messages(file))
            .IsEqualTo("the annotations of a member go before its '= value'");
    }
}
