using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Documents;

// Feature 039: ranges and edits counted in what the client counts in.
public sealed class PositionTests
{
    private const string Emoji = "\U0001f600";

    // An accent is one unit of UTF-16 and two of UTF-8; an emoji is two and four. They stand in front of the error.
    private static readonly string Line = $"  /* ação {Emoji} */ name: Strin;";

    [Test]
    [Arguments("utf-16", "\n")]
    [Arguments("utf-8", "\n")]
    [Arguments("utf-16", "\r\n")]
    [Arguments("utf-8", "\r\n")]
    [Arguments("utf-16", "\r")]
    public async Task Counts_columns_in_the_negotiated_encoding(string encoding, string newLine)
    {
        await using var session = await EditorSession.Open(new SampleProject(), [encoding]);
        var text = Samples.Schema.Replace("  name: String;", Line).Replace("\n", newLine);
        var at = text.IndexOf("Strin", StringComparison.Ordinal);

        var found = await session.OpenDocument("shop.goql", text);

        var start = session.PositionOf(text, at);
        var end = session.PositionOf(text, at + 5);

        await Assert
            .That(EditorSession.RangeOf(found[0]!))
            .IsEqualTo($"{start["line"]}:{start["character"]}-{end["line"]}:{end["character"]}");
    }

    [Test]
    [Arguments("utf-16", 2)]
    [Arguments("utf-8", 4)]
    public async Task An_error_over_an_emoji_covers_it_whole(string encoding, int width)
    {
        await using var session = await EditorSession.Open(new SampleProject(), [encoding]);

        var found = await session.OpenDocument("shop.goql", Samples.Schema + Emoji + "\n");

        var line = Samples.Schema.Count(x => x == '\n');
        await Assert.That(found.Count).IsGreaterThan(0);

        foreach (var diagnostic in found)
        {
            await Assert
                .That(EditorSession.RangeOf(diagnostic!))
                .IsEqualTo($"{line}:0-{line}:{width}");
        }
    }

    [Test]
    public async Task An_edit_may_take_half_of_an_emoji()
    {
        await using var session = await EditorSession.Open(new SampleProject(), ["utf-16"]);
        var text = $"# {Emoji}\n" + Samples.Schema;
        await session.OpenDocument("shop.goql", text);

        // The first half of the pair goes, and the second stays alone until it goes too.
        var halved = await session.Change("shop.goql", session.Edit("shop.goql", 2, 1, ""));
        var mended = await session.Change("shop.goql", session.Edit("shop.goql", 2, 1, "x"));

        var broken = await session.Change(
            "shop.goql",
            session.Edit(
                "shop.goql",
                session.TextOf("shop.goql").IndexOf("String", StringComparison.Ordinal),
                6,
                "Strin"
            )
        );

        await Assert.That(halved.Count).IsEqualTo(0);
        await Assert.That(mended.Count).IsEqualTo(0);
        await Assert.That(EditorSession.RangeOf(broken[0]!)).IsEqualTo("5:8-5:13");
    }

    [Test]
    public async Task A_position_past_the_end_is_the_end()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        await session.OpenDocument("shop.goql", Samples.Schema);
        var far = new System.Text.Json.Nodes.JsonObject { ["line"] = 900, ["character"] = 900 };

        var found = await session.Change(
            "shop.goql",
            new System.Text.Json.Nodes.JsonObject
            {
                ["range"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["start"] = far,
                    ["end"] = far.DeepClone(),
                },
                ["text"] = "\n",
            }
        );

        await Assert.That(found.Count).IsEqualTo(0);
    }
}
