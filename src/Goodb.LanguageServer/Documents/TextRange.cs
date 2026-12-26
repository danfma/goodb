namespace Goodb.LanguageServer.Documents;

/// <summary>What stands from one place of a text to another, which is not before it.</summary>
internal readonly record struct TextRange
{
    private TextRange(TextPosition start, TextPosition end)
    {
        Start = start;
        End = end;
    }

    public TextPosition Start { get; }

    public TextPosition End { get; }

    public static TextRange From(TextPosition start, TextPosition end) =>
        end.IsBefore(start)
            ? throw new ArgumentException("a range ends before it starts", nameof(end))
            : new TextRange(start, end);
}
