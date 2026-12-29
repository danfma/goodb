namespace Goodb.SourceGeneration.Completions;

/// <summary>The name of a module written before the point where a completion is asked (049).</summary>
/// <param name="Module">The module.</param>
/// <param name="Start">Where the name of the module begins.</param>
/// <param name="Word">Where the word after the point begins.</param>
internal sealed record ModuleBeforeCursor(string Module, int Start, int Word)
{
    public static ModuleBeforeCursor? At(string text, int offset)
    {
        var word = StartOfName(text, offset);

        if (word < 2 || text[word - 1] != '.')
        {
            return null;
        }

        var start = StartOfName(text, word - 1);

        return start == word - 1 || (start > 0 && text[start - 1] == '.')
            ? null
            : new ModuleBeforeCursor(text.Substring(start, word - 1 - start), start, word);
    }

    /// <summary>The text as if the name stood alone, with every other character where it is.</summary>
    public string Unqualified(string text) =>
        text.Substring(0, Start) + new string(' ', Word - Start) + text.Substring(Word);

    private static int StartOfName(string text, int end)
    {
        var start = end;

        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
        {
            start--;
        }

        return start;
    }
}
