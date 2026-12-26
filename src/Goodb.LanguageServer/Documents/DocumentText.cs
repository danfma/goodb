namespace Goodb.LanguageServer.Documents;

/// <summary>A text and where its lines start. A line ends as LSP says: with "\n", "\r\n" or "\r".</summary>
internal sealed class DocumentText(string content)
{
    private int[]? _lineStarts;

    public string Content { get; } = content;

    // Only looked for when a place is asked for: most files of a project have nothing to show. Two threads that ask at
    // once find the same.
    private int[] LineStarts => _lineStarts ??= LineStartsOf(Content);

    /// <summary>The text after the edit.</summary>
    public DocumentText With(ContentChange change, PositionEncoding encoding)
    {
        if (change.Range is not { } range)
        {
            return new DocumentText(change.Text);
        }

        var start = OffsetOf(range.Start, encoding);
        var end = OffsetOf(range.End, encoding);

        return new DocumentText(
            string.Concat(Content.AsSpan(0, start), change.Text, Content.AsSpan(end))
        );
    }

    /// <summary>The index of a place: past the end of a line is its end, and past the last line that of the text.</summary>
    public int OffsetOf(TextPosition position, PositionEncoding encoding)
    {
        if (position.Line >= LineStarts.Length)
        {
            return Content.Length;
        }

        var line = LineAt(position.Line);

        return LineStarts[position.Line] + encoding.IndexAt(line, position.Character);
    }

    /// <summary>The range of a run of characters, which is cut at the end of the text.</summary>
    public TextRange RangeOf(int start, int length, PositionEncoding encoding)
    {
        var first = Math.Min(start, Content.Length);
        var last = Math.Min(first + length, Content.Length);

        return TextRange.From(
            PositionOf(IsInsidePair(first) ? first - 1 : first, encoding),
            PositionOf(IsInsidePair(last) ? last + 1 : last, encoding)
        );
    }

    private TextPosition PositionOf(int index, PositionEncoding encoding)
    {
        var found = Array.BinarySearch(LineStarts, index);
        var line = found >= 0 ? found : ~found - 1;
        var before = Content.AsSpan(LineStarts[line], index - LineStarts[line]);

        return TextPosition.From(line, encoding.UnitsOf(before));
    }

    // The library reads one UTF-16 unit at a time, and may point at one half of an emoji.
    private bool IsInsidePair(int index) =>
        index > 0
        && index < Content.Length
        && char.IsSurrogatePair(Content[index - 1], Content[index]);

    // Without what ends it: a position past the end of a line is its end.
    private ReadOnlySpan<char> LineAt(int line)
    {
        var start = LineStarts[line];
        var end = line + 1 < LineStarts.Length ? LineStarts[line + 1] : Content.Length;

        return Content.AsSpan(start, end - start).TrimEnd("\r\n");
    }

    private static int[] LineStartsOf(string content)
    {
        var starts = new List<int> { 0 };
        var next = content.AsSpan().IndexOfAny('\r', '\n');
        var start = 0;

        while (next >= 0)
        {
            var end = start + next;

            var isPair =
                content[end] == '\r' && end + 1 < content.Length && content[end + 1] == '\n';

            start = end + (isPair ? 2 : 1);
            starts.Add(start);
            next = content.AsSpan(start).IndexOfAny('\r', '\n');
        }

        return [.. starts];
    }
}
