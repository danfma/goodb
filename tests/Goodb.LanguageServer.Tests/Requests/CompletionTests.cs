using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039, fifth slice: what may be written under the cursor, while the text does not parse.
public sealed class CompletionTests
{
    private const string Completion = "textDocument/completion";

    private const string Half = """
        module shop;

        query half() {
          from b in Book
          where b.ti
        }

        """;

    [Test]
    public async Task The_capability_is_announced_with_its_trigger_characters()
    {
        await using var session = await Open();

        var provider = session.Capabilities["completionProvider"]!;

        await Assert
            .That(provider["triggerCharacters"]!.ToJsonString())
            .IsEqualTo("""[".","@",":"]""");
    }

    [Test]
    public async Task A_member_is_offered_over_the_whole_word_that_is_written()
    {
        await using var session = await Open();
        session.Send("half.goql", Half);

        // In the middle of the word.
        var list = (await session.At(Completion, "half.goql", "ti\n", skip: 1))["result"]!;
        var title = ItemOf(list, "title");

        await Assert.That(list["isIncomplete"]!.GetValue<bool>()).IsFalse();
        await Assert.That(title["kind"]!.GetValue<int>()).IsEqualTo(5);
        await Assert.That(title["detail"]!.GetValue<string>()).Contains("String");
        await Assert.That(title["textEdit"]!["newText"]!.GetValue<string>()).IsEqualTo("title");
        await Assert.That(EditorSession.RangeOf(title["textEdit"]!)).IsEqualTo("4:10-4:12");
        await Assert.That(title["insertTextFormat"]).IsNull();
    }

    [Test]
    public async Task Items_are_sorted_as_they_are_listed_with_the_comment_above_them()
    {
        await using var session = await Open();
        session.Send("half.goql", "module shop;\nquery q() { from u in ");

        var answer = await session.At(Completion, "half.goql", "in ", skip: 3);
        var items = answer["result"]!["items"]!.AsArray();
        var orders = items.Select(x => x!["sortText"]!.GetValue<string>()).ToList();

        await Assert.That(orders).IsOrderedBy(x => x);

        await Assert
            .That(ItemOf(answer["result"]!, "User")["documentation"]!.GetValue<string>())
            .IsEqualTo("Who buys *books*.");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task The_body_of_an_insert_is_a_snippet_only_for_a_client_that_takes_them(
        bool takesSnippets
    )
    {
        await using var session = await Open(takesSnippets);
        session.Send("half.goql", "module shop;\nmutation add() {\n  insert Book b \n}\n");

        var answer = await session.At(Completion, "half.goql", "b \n", skip: 2);
        var body = ItemOf(answer["result"]!, "{ … }");
        var written = body["textEdit"]!["newText"]!.GetValue<string>();

        await Assert.That(written).Contains("b.title = ");
        await Assert
            .That(written.Contains("${1}", StringComparison.Ordinal))
            .IsEqualTo(takesSnippets);
        await Assert.That(body["insertTextFormat"] is not null).IsEqualTo(takesSnippets);
    }

    [Test]
    public async Task A_completion_right_after_an_edit_is_of_the_text_as_it_is()
    {
        await using var session = await Open();
        await session.OpenDocument("half.goql", Half);

        var index = Half.IndexOf("ti\n", StringComparison.Ordinal);
        session.SendChanges("half.goql", session.Edit("half.goql", index, 2, "ow"));

        var answer = await session.At(Completion, "half.goql", "ow\n", skip: 2);

        await Assert.That(Labels(answer)).Contains("owner");
    }

    [Test]
    public async Task A_name_of_another_file_that_was_just_saved_nowhere_is_offered()
    {
        await using var session = await Open();
        await session.OpenDocument("half.goql", Half);

        var answer = await session.At(Completion, "half.goql", "in Book", skip: 3);

        await Assert.That(Labels(answer)).Contains("User").And.Contains("Book");
    }

    [Test]
    public async Task In_a_comment_nothing_is_offered()
    {
        await using var session = await Open();
        session.Send("half.goql", "module shop;\n// from u in \n");

        var answer = await session.At(Completion, "half.goql", "in \n", skip: 3);

        await Assert.That(answer["result"]!["items"]!.AsArray()).IsEmpty();
    }

    [Test]
    public async Task In_a_migration_nothing_is_offered()
    {
        await using var session = await Open();
        session.Send("0001_first.goml", "migration first;\n\ninsert Book b { b.ti }\n");

        var answer = await session.At(Completion, "0001_first.goml", "ti }", skip: 2);

        await Assert.That(answer["result"]?["items"]?.AsArray().Count ?? 0).IsEqualTo(0);
    }

    private static JsonNode ItemOf(JsonNode list, string label) =>
        list["items"]!.AsArray().Single(x => x!["label"]!.GetValue<string>() == label)!;

    private static List<string> Labels(JsonObject answer) =>
        [.. answer["result"]!["items"]!.AsArray().Select(x => x!["label"]!.GetValue<string>())];

    private static async Task<EditorSession> Open(bool takesSnippets = false)
    {
        var project = new SampleProject();
        project.Save("schema.goql", AskedDocuments.Schema);
        var session = await EditorSession.Open(project, takesSnippets: takesSnippets);

        return session;
    }
}
