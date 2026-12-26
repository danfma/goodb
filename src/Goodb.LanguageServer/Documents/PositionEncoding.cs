using System.Text;

namespace Goodb.LanguageServer.Documents;

/// <summary>What the client counts the characters of a line in. A .NET string is counted in UTF-16.</summary>
internal abstract class PositionEncoding
{
    public static readonly PositionEncoding Utf8 = new Utf8Encoding();
    public static readonly PositionEncoding Utf16 = new Utf16Encoding();

    public abstract string Name { get; }

    /// <summary>How many units the text takes.</summary>
    public abstract int UnitsOf(ReadOnlySpan<char> text);

    /// <summary>The index of the line that <paramref name="units"/> lead to; its end when they are too many.</summary>
    public abstract int IndexAt(ReadOnlySpan<char> line, int units);

    /// <summary>UTF-8 when the client offers it, which spares a client in Rust the conversion; UTF-16 otherwise.</summary>
    /// <param name="offered">The names of the encodings that the client takes.</param>
    public static PositionEncoding Negotiate(IEnumerable<string> offered) =>
        offered.Contains(Utf8.Name) ? Utf8 : Utf16;

    private sealed class Utf8Encoding : PositionEncoding
    {
        public override string Name => "utf-8";

        public override int UnitsOf(ReadOnlySpan<char> text) => Encoding.UTF8.GetByteCount(text);

        // Units that lead into a character lead to its start.
        public override int IndexAt(ReadOnlySpan<char> line, int units)
        {
            var index = 0;
            var left = units;

            foreach (var rune in line.EnumerateRunes())
            {
                left -= rune.Utf8SequenceLength;

                if (left < 0)
                {
                    break;
                }

                index += rune.Utf16SequenceLength;
            }

            return index;
        }
    }

    private sealed class Utf16Encoding : PositionEncoding
    {
        public override string Name => "utf-16";

        public override int UnitsOf(ReadOnlySpan<char> text) => text.Length;

        public override int IndexAt(ReadOnlySpan<char> line, int units) =>
            Math.Min(units, line.Length);
    }
}
