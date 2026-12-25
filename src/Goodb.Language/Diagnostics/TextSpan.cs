namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>A run of characters of a file.</summary>
internal readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;

    public static TextSpan FromBounds(int start, int end) => new(start, end - start);
}
