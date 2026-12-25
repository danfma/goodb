using System.Globalization;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Which types a literal can be a value of, in an expression and as what a mutation assigns.</summary>
internal static class LiteralTypes
{
    public static GoodbType? OfText(string text, GoodbType? expected)
    {
        var type = expected ?? GoodbType.String;

        return IsValueOf(text, isQuoted: true, type) ? type : null;
    }

    public static GoodbType? OfNumber(string text, GoodbType? expected)
    {
        var type = expected ?? NaturalType(text);

        return IsValueOf(text, isQuoted: false, type) ? type : null;
    }

    /// <summary>Whether a literal, in quotes or a number, is a value of the type.</summary>
    public static bool IsValueOf(string text, bool isQuoted, GoodbType type) =>
        isQuoted ? IsTextValueOf(text, type) : type.IsNumeric && Fits(text, type);

    /// <summary>
    /// Whether a member of the type takes the literal as it is assigned: a value of the type, or a <c>Decimal</c> in
    /// quotes, which an expression reads as a text and not as a number.
    /// </summary>
    public static bool CanBeAssigned(string text, bool isQuoted, GoodbType type) =>
        IsValueOf(text, isQuoted, type)
        || (isQuoted && type == GoodbType.Decimal && DecimalLiteral.TryParse(text, out _));

    // C# reads a whole number as an integer type and one with a fraction or an exponent as a double (025 FR-004).
    public static GoodbType NaturalType(string text) =>
        text.IndexOfAny(['.', 'e', 'E']) >= 0 ? GoodbType.Double
        : Fits(text, GoodbType.Int) ? GoodbType.Int
        : Fits(text, GoodbType.Long) ? GoodbType.Long
        : GoodbType.Decimal;

    public static bool Fits(string text, GoodbType type)
    {
        const NumberStyles integer = NumberStyles.AllowLeadingSign;
        var invariant = CultureInfo.InvariantCulture;

        return type.Name switch
        {
            "Byte" => byte.TryParse(text, integer, invariant, out _),
            "Short" => short.TryParse(text, integer, invariant, out _),
            "Int" => int.TryParse(text, integer, invariant, out _),
            "Long" => long.TryParse(text, integer, invariant, out _),
            "Decimal" => DecimalLiteral.TryParse(text, out _),
            "Float" or "Double" => RealLiteral.IsInRange(text, type.Name),
            _ => true,
        };
    }

    // A DateTime has to say which instant it is and a LocalDateTime must not; a Json has to be a document.
    private static bool IsTextValueOf(string text, GoodbType type) =>
        type.Name switch
        {
            "String" => true,
            "Char" => text.Length == 1,
            "Uuid" => UuidLiteral.TryParse(text, out _),
            "DateTime" => InstantLiteral.TryParse(text, out _),
            "LocalDateTime" => LocalDateTimeLiteral.TryParse(text, out _),
            "Date" => DateLiteral.TryParse(text, out _),
            "Time" => TimeLiteral.TryParse(text, out _),
            "Json" or "JsonText" => JsonDocumentText.IsValid(text, type.Name),
            _ => false,
        };
}
