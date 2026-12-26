using Goodb.LanguageServer.Documents;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Documents;

// Feature 039: positions of LSP over a .NET string.
public sealed class DocumentTextTests
{
    // 'a', an emoji of two UTF-16 units and four bytes, 'b'.
    private const string Line = "a\U0001f600b";

    [Test]
    public async Task A_run_that_starts_and_ends_inside_a_pair_takes_the_whole_of_it()
    {
        var range = new DocumentText(Line).RangeOf(2, 0, PositionEncoding.Utf16);

        await Assert.That(range.Start.Character).IsEqualTo(1);
        await Assert.That(range.End.Character).IsEqualTo(3);
    }

    [Test]
    public async Task A_position_inside_the_bytes_of_a_character_is_its_start()
    {
        var text = new DocumentText(Line).With(Insert(3, "x"), PositionEncoding.Utf8);

        await Assert.That(text.Content).IsEqualTo("ax\U0001f600b");
    }

    [Test]
    public async Task A_line_ends_at_any_of_the_three_ends_of_lsp_and_at_no_other()
    {
        var text = new DocumentText("a\r\nb\rc\nd\u2028e");

        var range = text.RangeOf(text.Content.Length, 0, PositionEncoding.Utf16);

        await Assert.That(range.Start.Line).IsEqualTo(3);
        await Assert.That(range.Start.Character).IsEqualTo(3);
    }

    private static ContentChange Insert(int character, string text)
    {
        var at = TextPosition.From(0, character);

        return new ContentChange(TextRange.From(at, at), text);
    }
}
