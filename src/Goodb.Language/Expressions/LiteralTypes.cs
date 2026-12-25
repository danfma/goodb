using System.Globalization;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Which types a literal can be a value of.</summary>
internal static class LiteralTypes
{
    public static GoodbType? OfText(string text, GoodbType? expected)
    {
        if (expected is not { } type)
        {
            return GoodbType.String;
        }

        var fits =
            type.IsJson
            || type.Name == "String"
            || (type.Name == "Char" && text.Length == 1)
            || IsMomentOrUuid(text, type);

        return fits ? type : null;
    }

    // What a value is bound from says which text is one: a DateTime needs an offset, a LocalDateTime must have none.
    private static bool IsMomentOrUuid(string text, GoodbType type) =>
        (type.IsTemporal || type.Name == "Uuid")
        && LiteralValue.OfText(type.Name, text) is not null;

    public static GoodbType? OfNumber(string text, GoodbType? expected)
    {
        var type = expected ?? NaturalType(text);

        return type.IsNumeric && Fits(text, type) ? type : null;
    }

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
            "Decimal" => decimal.TryParse(text, NumberStyles.Float, invariant, out _),
            "Float" or "Double" => RealLiteral.IsInRange(text, type.Name),
            _ => true,
        };
    }
}
