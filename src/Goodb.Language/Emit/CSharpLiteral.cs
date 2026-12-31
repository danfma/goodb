using System.Globalization;
using System.Text;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Writes a literal of a unit as the C# constant of its type.</summary>
internal static class CSharpLiteral
{
    /// <summary>The constant of a value of <paramref name="type"/>: a number, a <c>Bool</c>, a <c>String</c> or a <c>Char</c>.</summary>
    /// <param name="text">The literal, without its quotes. It has to be a value of the type.</param>
    /// <param name="type">The type.</param>
    public static string Of(string text, GoodbType type) =>
        type.Name switch
        {
            "String" => Quoted(text, '"'),
            "Char" => Quoted(text, '\''),
            "Bool" => text,
            _ => Number(text, type),
        };

    /// <summary>A number with what C# asks for to give it the type.</summary>
    public static string Number(string text, GoodbType type) =>
        type.Name switch
        {
            "Byte" => "(byte)" + text,
            "Short" => "(short)" + text,
            "Long" => text + "L",
            "Float" => text + "f",
            "Double" => text + "d",
            "Decimal" => text + "m",
            _ => text,
        };

    private static string Quoted(string text, char quote)
    {
        var written = new StringBuilder(text.Length + 2).Append(quote);

        foreach (var character in text)
        {
            written.Append(
                character switch
                {
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    _ when character == quote => "\\" + character,
                    _ when IsUnseen(character) => "\\u"
                        + ((int)character).ToString("x4", CultureInfo.InvariantCulture),
                    _ => character.ToString(),
                }
            );
        }

        return written.Append(quote).ToString();
    }

    // What would end the line of the code, or what nobody would see in it. Two halves of one character are the same
    // value written apart.
    private static bool IsUnseen(char character) =>
        CharUnicodeInfo.GetUnicodeCategory(character)
            is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned;
}
