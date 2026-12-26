namespace Goodb.LanguageServer.Documents;

/// <summary>A place in a text by its line and the units of the negotiated encoding before it, both from zero.</summary>
internal readonly record struct TextPosition
{
    private TextPosition(int line, int character)
    {
        Line = line;
        Character = character;
    }

    public int Line { get; }

    public int Character { get; }

    public static TextPosition From(int line, int character)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfNegative(character);

        return new TextPosition(line, character);
    }

    public bool IsBefore(TextPosition other) =>
        Line < other.Line || (Line == other.Line && Character < other.Character);
}
