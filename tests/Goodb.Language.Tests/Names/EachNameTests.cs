using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>The names of <c>sum(u.books.each.pages)</c> (087): the member is that of the item, wherever it is read.</summary>
public sealed class EachNameTests
{
    private const string Path = "/sample/app.goql";

    private const string Text = """
        module shop

        entity User {
          id: Int @primary
          books: Set<Book>
        }

        entity Book {
          id: Int @primary
          owner: User
          pages: Int
        }

        query q() {
          from u in User
          let all = (from b in u.books select b)
          select { a = sum(u.books.each.pages); b = max(all.each.pages) }
        }

        query grouped() {
          from b in Book
          group b by b.owner into g
          select { g.owner; pages = sum(g.each.pages) }
        }

        """;

    [Test]
    public async Task The_member_leads_to_its_declaration_and_is_among_its_references()
    {
        var names = Names();
        var asked = names.At(Path, Text.IndexOf("pages); b", StringComparison.Ordinal))!;

        await Assert
            .That(asked.Declaration!.TextSpan.Start)
            .IsEqualTo(Text.IndexOf("pages: Int", StringComparison.Ordinal));

        var found = NameReferences.Find(names, [Path], asked, withDeclarations: true).Count;

        await Assert.That(found).IsEqualTo(4);
    }

    [Test]
    [Arguments("u.books.each", NameKind.RowAlias)]
    [Arguments("books.each", NameKind.Member)]
    [Arguments("each.pages); b", NameKind.RowAlias)]
    [Arguments("all.each", NameKind.Let)]
    [Arguments("g.each", NameKind.GroupAlias)]
    [Arguments("each.pages) }\n}\n\nquery", NameKind.RowAlias)]
    [Arguments("pages) }\n}\n\nquery", NameKind.Member)]
    public async Task Every_name_of_the_form_is_told(string marker, object kind)
    {
        var name = Names().At(Path, Text.IndexOf(marker, StringComparison.Ordinal));

        await Assert.That((object?)name?.Kind).IsEqualTo(kind);
    }

    private static NameIndex Names()
    {
        var names = new NameIndex();
        ProjectCheck.Run([new(Path, Text)], RepositoryProjects.Settings, names);

        return names;
    }
}
