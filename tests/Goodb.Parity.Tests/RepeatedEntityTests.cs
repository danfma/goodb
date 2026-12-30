using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Parity.Tests;

// Feature 036: an entity that two files declare is reported once, and nothing that only follows from it is.
public sealed class RepeatedEntityTests
{
    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    // The list is in the second file, beside an element that the first file declares too.
    private const string Shelved = """
        module app

        entity Book {
          id: Int @primary
          chapters: List<Chapter>(index: position)
        }

        entity Chapter {
          id: Int @primary
          book: Book
          position: Int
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
                "module app\n\nentity Book { id: Int @primary }\n"
                    + "entity Chapter { id: Int @primary; book: Book; position: Int }"
            ),
            // The first Chapter has a book to give, and only the position is the list's to compute.
            (
                "schema/b.goql",
                Shelved.Replace(
                    "add(id: Int) { insert Chapter c { c.id = id } }",
                    "add(id: Int, book: Int) { insert Chapter c { c.id = id; c.book.id = book } }"
                )
            ),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM013", "ORM013"]);
    }

    // With no member to keep the position in, which is for ORM013 to say and no more.
    [Test]
    public async Task An_insert_is_not_told_to_give_the_position_of_a_list_of_a_repeated_element()
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app\n\nentity Chapter { id: Int @primary }"),
            ("schema/b.goql", Shelved),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM013"]);
    }

    // The first Chapter counts and no list reaches it, so nothing fills its position.
    [Test]
    public async Task An_insert_is_told_to_give_the_position_that_only_the_repeated_element_has_a_list_for()
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app\n\nentity Chapter { id: Int @primary; position: Int }"),
            ("schema/b.goql", Shelved),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM013", "ORM026"]);
    }

    [Test]
    public async Task A_member_that_refers_to_the_second_of_two_names_differing_in_case_is_read()
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app\n\nentity User { id: Int @primary; name: String }"),
            (
                "schema/b.goql",
                """
                module app

                entity USER { id: Int @primary; name: String }

                entity Post { id: Int @primary; writer: USER }

                query by_writer() { from p in Post where p.writer.name == "a" select p }

                query shaped() { from p in Post select p { id; writer: { name } } }

                mutation write(id: Int, writer: Int) { insert Post p { p.id = id; p.writer = writer } }
                """
            ),
        };

        await Assert.That(Both(files)).IsEquivalentTo(["ORM131"]);
    }

    [Test]
    public async Task An_entity_named_like_the_record_of_the_session_is_told_once()
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app\n\nsession tenant_id: Uuid\n"),
            ("schema/b.goql", "module app\n\nentity AppSessionValues { id: Int @primary }\n"),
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
