using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039: where what is named is named, in the project and in the file, and what a file declares.
public sealed class ReferencesTests
{
    private const string References = "textDocument/references";
    private const string Highlight = "textDocument/documentHighlight";
    private const string Symbols = "textDocument/documentSymbol";

    [Test]
    [Arguments("referencesProvider")]
    [Arguments("documentHighlightProvider")]
    [Arguments("documentSymbolProvider")]
    public async Task The_capability_is_announced(string capability)
    {
        await using var session = await Open();

        await Assert.That(session.Capabilities[capability]!.GetValue<bool>()).IsTrue();
    }

    [Test]
    public async Task References_are_found_in_files_that_are_not_open()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var found = await Asked(session, "title ==", includeDeclaration: true);

        await Assert
            .That(found)
            .IsEqualTo("schema.goql 10:2-10:7, units.goql 5:10-5:15, units.goql 6:19-6:24");
    }

    [Test]
    public async Task The_declaration_is_left_out_when_it_is_not_asked_for()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var found = await Asked(session, "title ==", includeDeclaration: false);

        await Assert.That(found).IsEqualTo("units.goql 5:10-5:15, units.goql 6:19-6:24");
    }

    [Test]
    public async Task A_name_that_no_file_declares_has_no_references()
    {
        await using var session = await Open();
        session.Send("units.goql", AskedDocuments.Units);

        var found = await Asked(session, "String", includeDeclaration: true);

        await Assert.That(found).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task The_highlights_of_a_file_tell_read_from_write()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var answer = await session.At(Highlight, "units.goql", "next = ");

        await Assert
            .That(
                string.Join(
                    ", ",
                    answer["result"]!
                        .AsArray()
                        .Select(x => $"{EditorSession.RangeOf(x!)} {x!["kind"]}")
                )
            )
            .IsEqualTo("4:6-4:10 3, 6:11-6:15 2");
    }

    [Test]
    public async Task The_symbols_of_a_file_nest()
    {
        await using var session = await Open();
        session.Send("schema.goql", AskedDocuments.Schema);

        var answer = await session.Client.Request(
            Symbols,
            new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = session.Project.UriOf("schema.goql"),
                },
            }
        );

        var user = answer["result"]!.AsArray()[1]!;

        await Assert
            .That(Told(answer["result"]!.AsArray()))
            .IsEqualTo("shop 2, User 5 (id 8, name 8), Book 5 (id 8, title 8, owner 8)");

        await Assert.That(EditorSession.RangeOf(user)).IsEqualTo("3:0-6:1");

        await Assert
            .That(
                EditorSession.RangeOf(
                    new JsonObject { ["range"] = user["selectionRange"]!.DeepClone() }
                )
            )
            .IsEqualTo("3:7-3:11");
    }

    [Test]
    public async Task A_query_without_from_and_its_results_appear_in_references_highlights_and_symbols()
    {
        const string rowless = """
            module shop;

            query book_page(label: String?) {
              let fallback = label ?? "none"
              select {
                items = (from b in Book order by b.id select b { id, title }),
                total = (from b in Book select b).Count(),
                fallback
              }
            }
            """;

        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", rowless);

        var references = await Asked(session, "title }", includeDeclaration: true);

        await Assert.That(references).IsEqualTo("schema.goql 10:2-10:7, units.goql 5:57-5:62");

        var highlight = await session.At(Highlight, "units.goql", "fallback = ");

        await Assert
            .That(
                string.Join(
                    ", ",
                    highlight["result"]!
                        .AsArray()
                        .Select(x => $"{EditorSession.RangeOf(x!)} {x!["kind"]}")
                )
            )
            .IsEqualTo("3:6-3:14 3, 7:4-7:12 2");

        var symbols = await session.Client.Request(
            Symbols,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf("units.goql") },
            }
        );

        await Assert.That(Told(symbols["result"]!.AsArray())).IsEqualTo("shop 2, book_page 6");
    }

    private static string Told(JsonArray symbols) =>
        string.Join(
            ", ",
            symbols.Select(x =>
                $"{x!["name"]} {x["kind"]}"
                + (
                    x["children"]!.AsArray().Count == 0
                        ? string.Empty
                        : $" ({Told(x["children"]!.AsArray())})"
                )
            )
        );

    private static async Task<string> Asked(
        EditorSession session,
        string marker,
        bool includeDeclaration
    )
    {
        var text = session.TextOf("units.goql");

        var answer = await session.Client.Request(
            References,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf("units.goql") },
                ["position"] = session.PositionOf(
                    text,
                    text.IndexOf(marker, StringComparison.Ordinal)
                ),
                ["context"] = new JsonObject { ["includeDeclaration"] = includeDeclaration },
            }
        );

        return string.Join(
            ", ",
            answer["result"]!
                .AsArray()
                .Select(x =>
                    $"{Path.GetFileName(new Uri(x!["uri"]!.GetValue<string>()).LocalPath)} "
                    + EditorSession.RangeOf(x)
                )
        );
    }

    private static Task<EditorSession> Open() => EditorSession.Open(new SampleProject());
}
