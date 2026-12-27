using System;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Features 048 and ORM548: two things of a schema that would be generated under one name.
public sealed class GeneratedNameClashTests
{
    [Test]
    [Arguments(
        "entity Product { id: Long @primary; tags_old: Set<String>(table: \"a\"); } "
            + "entity Product_tags { id: Long @primary; old: Set<String>(table: \"b\"); }",
        "Product.tags_old",
        "Product_tags.old"
    )]
    [Arguments(
        "entity Product { id: Long @primary; titles: Set<String>(table: \"a\"); Titles: Set<String>(table: \"b\"); }",
        "Product.titles",
        "Product.Titles"
    )]
    [Arguments(
        "entity Product { id: Long @primary; tags: Set<String>(table: \"a\"); } "
            + "entity Product_tagsTable { id: Long @primary; }",
        "Product.tags",
        "Product_tagsTable"
    )]
    [Arguments(
        "entity Product_tagsTable { id: Long @primary; } "
            + "entity Product { id: Long @primary; tags: Set<String>(table: \"a\"); }",
        "Product_tagsTable",
        "Product.tags"
    )]
    [Arguments(
        "struct Product_tagsTableBinding { x: Int; } "
            + "entity Product { id: Long @primary; tags: Set<String>(table: \"a\"); }",
        "Product_tagsTableBinding",
        "Product.tags"
    )]
    [Arguments(
        "entity Product { id: Long @primary; tags: Set<String>(table: \"a\"); } "
            + "struct Product_tagsTableBinding { x: Int; }",
        "Product.tags",
        "Product_tagsTableBinding"
    )]
    public async Task Two_things_of_one_name_are_told_and_nothing_else_fails(
        string schema,
        string first,
        string later
    )
    {
        var files = new[] { ("schema/app.goql", "module app; " + schema) };

        var said = Filled.DiagnosticsOfSchemas(files);
        var errors = Errors(files);

        await Assert
            .That(said.Count(x => x.Contains("ORM548", StringComparison.Ordinal)))
            .IsEqualTo(1);
        await Assert
            .That(said.Single(x => x.Contains("ORM548", StringComparison.Ordinal)))
            .Contains(first);
        await Assert
            .That(said.Single(x => x.Contains("ORM548", StringComparison.Ordinal)))
            .Contains(later);
        await Assert.That(errors).IsEmpty();
    }

    // Two files of one namespace, so no hash of a file keeps them apart.
    [Test]
    public async Task Two_tables_of_one_name_in_two_files_are_told_too()
    {
        var files = new[]
        {
            (
                "schema/a.goql",
                "module app; entity Product { id: Long @primary; tags_old: Set<String>(table: \"a\"); }"
            ),
            (
                "schema/b.goql",
                "module app; entity Product_tags { id: Long @primary; old: Set<String>(table: \"b\"); }"
            ),
        };

        await Assert.That(Filled.DiagnosticsOfSchemas(files).Single()).Contains("ORM548");
        await Assert.That(Errors(files)).IsEmpty();
    }

    // Their classes are two types, and their files one name to the generator, which hashes neither.
    [Test]
    public async Task Two_tables_that_differ_in_case_in_two_files_are_told()
    {
        var files = new[]
        {
            (
                "schema/a.goql",
                "module app; entity Product { id: Long @primary; tags_old: Set<String>(table: \"a\"); }"
            ),
            (
                "schema/b.goql",
                "module app; entity Product_Tags { id: Long @primary; old: Set<String>(table: \"b\"); }"
            ),
        };

        await Assert.That(Filled.DiagnosticsOfSchemas(files).Single()).Contains("ORM548");
        await Assert.That(Errors(files)).IsEmpty();
    }

    // Two of the three are one type, and the first differs from them in case.
    [Test]
    public async Task Three_tables_of_which_two_are_the_same_and_one_differs_in_case_are_told()
    {
        var files = new[]
        {
            (
                "schema/a.goql",
                "module app; entity P { id: Long @primary; a_B_c: Set<String>(table: \"a\"); }"
            ),
            (
                "schema/b.goql",
                "module app; entity P_a { id: Long @primary; b_c: Set<String>(table: \"b\"); }"
            ),
            (
                "schema/c.goql",
                "module app; entity P_a_b { id: Long @primary; c: Set<String>(table: \"c\"); }"
            ),
        };

        await Assert.That(Filled.DiagnosticsOfSchemas(files).Length).IsEqualTo(2);
        await Assert.That(Errors(files)).IsEmpty();
    }

    // A name that differs from that of a binding by more than case builds today.
    [Test]
    public async Task A_schema_that_builds_is_told_nothing()
    {
        var files = new[]
        {
            (
                "schema/app.goql",
                "module app; entity Product { id: Long @primary; tags: Set<String>(table: \"a\"); } "
                    + "entity Product_Tags { id: Long @primary; }"
            ),
        };

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(Errors(files)).IsEmpty();
    }

    // They are two types in C#; it is the names of their files that the generator takes for one.
    [Test]
    [Arguments("struct ItemA { x: Int; } struct Itema { x: Int; }", "")]
    [Arguments("struct ItemA { x: Int; } entity Itema { id: Long @primary; }", "")]
    [Arguments("entity Itema { id: Long @primary; }", "struct ItemA { x: Int; }")]
    [Arguments("struct ItemA { x: Int; }", "struct Itema { x: Int; }")]
    public async Task A_struct_whose_name_differs_in_case_alone_has_a_file_of_its_own(
        string schema,
        string other
    )
    {
        var files = new[]
        {
            ("schema/a.goql", "module app; " + schema),
            ("schema/b.goql", "module app; " + other),
        };

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(Errors(files)).IsEmpty();
    }

    // What the C# compiler and the generator say of what was generated, ORM548 aside.
    private static string[] Errors((string Path, string Text)[] files) =>
        [
            .. GeneratedCodeCompilation
                .Errors(
                    [.. files.Select(x => new TestAdditionalText(x.Path, x.Text))],
                    string.Empty
                )
                .Select(x => x.ToString()),
        ];
}
