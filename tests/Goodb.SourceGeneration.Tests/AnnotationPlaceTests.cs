using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 038: what declares one thing in a line takes its annotations after its type, or its name; an entity and a trait take
// them in front.
public sealed class AnnotationPlaceTests
{
    private const string Id = "id: Int @primary;";

    [Test]
    [Arguments("module d; entity E { id: Long @primary @generated; }")]
    [Arguments("module d @schema(\"vendas\"); entity E { id: Int @primary; }")]
    [Arguments(
        "module d; scalar Money extending Decimal @min(0); entity E { id: Int @primary; m: Money; }"
    )]
    [Arguments("module d; entity E { id: Int @primary; name: String? @max_length(120) @unique; }")]
    [Arguments(
        "module d; entity U { id: Int @primary; } entity E { id: Int @primary; owner: U? @column(\"cod_dono\"); }"
    )]
    [Arguments(
        "module d; @table(\"tb\") entity E { id: Int @primary; a: Int; b: Int; rules { unique(a, b); } }"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; code: String @unique\n    @column(\"cod\")\n    @regex(\"^a$\"); }"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; tags: Set<String> @column(\"etiquetas\"); titles: Map<String, String> @column(\"nomes\"); }"
    )]
    [Arguments(
        "module d; alias Tags = Set<String>; entity E { id: Int @primary; tags: Tags @column(\"etiquetas\"); }"
    )]
    public async Task Takes_the_annotations_in_their_place(string schema)
    {
        await Assert.That(string.Join("\n", Filled.Diagnostics(schema))).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments(
        "module d; entity E { @primary @generated id: Long; }",
        "an annotation before a member was removed; write 'id: Long @primary @generated;'"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; @max_length(120) @unique @column(\"n\") name: String?; }",
        "an annotation before a member was removed; write 'name: String? @max_length(120) @unique @column(\"n\");'"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; @unique name: String @max_length(3); }",
        "an annotation before a member was removed; write 'name: String @unique @max_length(3);'"
    )]
    [Arguments(
        "module d; @min(0) @max(9) scalar S extending Int; entity E { id: Int @primary; s: S; }",
        "an annotation before 'scalar' was removed; write 'scalar S extending Int @min(0) @max(9);'"
    )]
    [Arguments(
        "@schema(\"vendas\") module d; entity E { id: Int @primary; }",
        "an annotation before 'module' was removed; write 'module d @schema(\"vendas\");'"
    )]
    [Arguments(
        "module d; entity U { id: Int @primary; } entity E { id: Int @primary; @column(\"c\") owner: U; }",
        "an annotation before a member was removed; write 'owner: U @column(\"c\");'"
    )]
    [Arguments(
        "module d; entity E { id: Int @primary; @column(\"etiquetas\") tags: Set<String>; }",
        "an annotation before a member was removed; write 'tags: Set<String> @column(\"etiquetas\");'"
    )]
    public async Task Tells_the_old_place_once(string old, string message)
    {
        await Assert
            .That(string.Join("\n", Filled.Diagnostics(old)))
            .IsEqualTo($"ORM105 {message}");
    }

    [Test]
    public async Task Says_a_repeated_annotation_beside_the_old_place()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} @unique a: Int @unique; }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
        await Assert
            .That(diagnostics)
            .Contains(
                "ORM105 an annotation before a member was removed; write the annotations in their place "
                    + "once what else is wrong with the declaration is fixed"
            );
        await Assert
            .That(diagnostics.Count(x => x.StartsWith("ORM107 ", System.StringComparison.Ordinal)))
            .IsEqualTo(1);
    }

    [Test]
    [Arguments(
        "@table(\"t\")",
        "entity E @table(\"t\") { id: Int @primary; }",
        "'@table' goes before 'entity E', not after its name"
    )]
    [Arguments(
        "@table(\"t\")",
        "trait T { } entity E extending T @table(\"t\") { id: Int @primary; }",
        "'@table' goes before 'entity E', not after its name"
    )]
    [Arguments(
        "@check(a > 0)",
        "abstract entity B @check(a > 0) { a: Int; } entity E extending B { id: Int @primary; }",
        "'@check' goes in the 'rules' block of 'abstract entity B', not after its name"
    )]
    [Arguments(
        "@check(a > 0)",
        "trait T @check(a > 0) { a: Int; } entity E extending T { id: Int @primary; }",
        "'@check' goes in the 'rules' block of 'trait T', not after its name"
    )]
    public async Task Refuses_an_annotation_after_the_name_of_an_entity(
        string annotation,
        string declarations,
        string expected
    )
    {
        await Assert
            .That(string.Join("\n", Filled.Diagnostics($"module d; {declarations}")))
            .IsEqualTo($"ORM036 {expected}");
    }

    [Test]
    public async Task Refuses_an_annotation_before_the_base_of_a_scalar()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; scalar S @min(0) extending Int; entity E {{ {Id} s: S; }}"
        );

        await Assert
            .That(string.Join("\n", diagnostics))
            .IsEqualTo("ORM036 '@min' goes after the base type: 'scalar S extending Int @min(0);'");
    }

    [Test]
    public async Task Refuses_an_annotation_after_an_alias()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; alias Code = String @max_length(3); entity E {{ {Id} c: Code; }}"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM036 '@max_length' does not go");
    }

    [Test]
    public async Task Shows_the_option_of_a_removed_annotation_written_after_a_collection()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity L {{ {Id} at: Int; e: E; }} entity E {{ {Id} lines: List<L> @order_by(at); }}"
        );

        await Assert
            .That(string.Join("\n", diagnostics))
            .IsEqualTo("ORM105 '@order_by' was removed; write 'lines: List<L>(order: at);'");
    }

    [Test]
    [Arguments(
        "id: Int @primary { constraint unique; }",
        "'{ … }' was removed; write 'id: Int @primary @unique;'"
    )]
    [Arguments(
        "@primary id: Int { constraint unique; }",
        "'{ … }' was removed; write 'id: Int @primary @unique;'"
    )]
    [Arguments(
        "@column(\"k\") id: Int primary;",
        "'primary' was removed; write 'id: Int @column(\"k\") @primary;'"
    )]
    public async Task Puts_every_annotation_after_the_type_in_the_text_of_an_old_form(
        string member,
        string message
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {member} }}");

        await Assert.That(string.Join("\n", diagnostics)).IsEqualTo($"ORM105 {message}");
    }

    // The ';' that is missing is said; what follows keeps its annotations.
    [Test]
    [Arguments("module d")]
    [Arguments("module d @schema(\"s\")")]
    [Arguments("module d; scalar S extending Int @min(0)")]
    public async Task Leaves_the_annotations_of_the_next_entity_to_it(string unfinished)
    {
        var diagnostics = Filled.Diagnostics(
            $"{unfinished}\n@table(\"tb_e\")\nentity E {{ {Id} }}"
        );

        await Assert.That(diagnostics.Single()).Contains("expected ';'");
    }

    [Test]
    public async Task A_block_after_a_collection_shows_no_annotation_it_would_refuse()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity L { id: Int @primary; e: E; } entity E { id: Int @primary; lines: Set<L> @column(\"c\") { } }"
        );

        await Assert.That(string.Join("\n", diagnostics)).Contains("'lines: Set<L>;'");
    }

    // The ';' is what is missing: the annotation on the line of the module is not of what follows.
    [Test]
    public async Task A_module_without_its_semicolon_keeps_its_annotation()
    {
        var diagnostics = Filled.Diagnostics(
            "module d @schema(\"s\")\nentity E { id: Int @primary; }",
            "query all() { from e in E select e }"
        );

        var unit = Filled.Diagnostics(
            "module d @schema(\"s\")\nquery all() { from e in E select e }\nentity E { id: Int @primary; }"
        );

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(string.Join("\n", unit)).DoesNotContain("ORM036");
    }

    // A module may be called as a declaration is: what follows its name is what says that it is one.
    [Test]
    [Arguments("entity")]
    [Arguments("abstract")]
    [Arguments("scalar")]
    [Arguments("trait")]
    [Arguments("alias")]
    [Arguments("query")]
    [Arguments("mutation")]
    [Arguments("group")]
    public async Task A_module_named_as_a_declaration_takes_its_annotation(string name)
    {
        var diagnostics = Filled.Diagnostics($"module {name} @schema(\"s\"); entity E {{ {Id} }}");

        await Assert.That(string.Join("\n", diagnostics)).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("@table(\"x\")", "table")]
    [Arguments("@table(\"x\", schema: \"s\")", "table")]
    public async Task A_module_without_its_semicolon_is_told_where_the_next_line_starts(
        string next,
        string found
    )
    {
        var diagnostics = Filled.Diagnostics(
            $"module d @schema(\"s\")\n{next}\nentity E {{ {Id} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).EndsWith($"found '{found}'");
    }

    [Test]
    [Arguments("@table(\"x\")")]
    public async Task An_alias_without_its_semicolon_leaves_the_annotations_of_the_next_entity(
        string next
    )
    {
        var diagnostics = Filled.Diagnostics(
            $"module d;\nalias Title = String\n{next}\nentity E {{ {Id} t: Title; }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 ");
    }

    // A constraint over a member that is not there is said only where it was applied to the entity.
    [Test]
    public async Task An_alias_without_its_semicolon_does_not_drop_what_the_next_entity_says()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d;\nalias Title = String\nentity E {{ {Id} t: Title; rules {{ unique(nope); }} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
        await Assert.That(string.Join("\n", diagnostics)).Contains("nope");
    }
}
