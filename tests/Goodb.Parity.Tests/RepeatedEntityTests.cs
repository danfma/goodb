using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Parity.Tests;

// Feature 036: an entity that two files declare is reported once, and nothing that only follows from it is.
public sealed class RepeatedEntityTests
{
    // The list is in the second file, beside an element that the first file declares too.
    private const string Shelved = """
        module app;

        entity Book {
          @primary id: Int;
          chapters: List<Chapter>(index: position);
        }

        entity Chapter {
          @primary id: Int;
          book: Book;
          position: Int;
        }

        mutation add(id: Int) { insert Chapter c { c.id = id } }
        """;

    [Test]
    public async Task An_insert_is_not_told_to_give_the_position_when_the_owner_is_repeated_too()
    {
        var files = new List<(string, string)>
        {
            (
                "schema/a.goql",
                "module app;\n\nentity Book { @primary id: Int; }\n"
                    + "entity Chapter { @primary id: Int; book: Book; position: Int; }"
            ),
            // The first Chapter has a book to give, and only the position is the list's to compute.
            (
                "schema/b.goql",
                Shelved.Replace(
                    "add(id: Int) { insert Chapter c { c.id = id } }",
                    "add(id: Int, book: Int) { insert Chapter c { c.id = id c.book = book } }"
                )
            ),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM013", "ORM013"]);
    }

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("entity Chapter { @primary id: Int; position: Int; }")]
    // With no member to keep the position in, which is for ORM013 to say and no more.
    [Arguments("entity Chapter { @primary id: Int; }")]
    public async Task An_insert_is_not_told_to_give_the_position_of_a_list_of_a_repeated_element(
        string first
    )
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app;\n\n" + first),
            ("schema/b.goql", Shelved),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM013"]);
    }

    [Test]
    public async Task A_member_that_refers_to_the_second_of_two_names_differing_in_case_is_read()
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app;\n\nentity User { @primary id: Int; name: String; }"),
            (
                "schema/b.goql",
                """
                module app;

                entity USER { @primary id: Int; name: String; }

                entity Post { @primary id: Int; writer: USER; }

                query by_writer() { from p in Post where p.writer.name == "a" select p }

                query shaped() { from p in Post select p { id, writer: { name } } }

                mutation write(id: Int, writer: Int) { insert Post p { p.id = id p.writer = writer } }
                """
            ),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM131"]);
    }

    // The ids that both say.
    private static List<string> Both(IReadOnlyList<(string, string)> files)
    {
        var library = Reports.OfTheLibrary(files, Settings);
        var generator = Reports.OfTheGenerator(files, Settings);
        var differences = library.Except(generator).Concat(generator.Except(library)).ToList();

        return differences.Count > 0
            ? [.. differences]
            : [.. library.Select(x => x.Split(" | ")[0])];
    }
}
