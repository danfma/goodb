using System.Globalization;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Which types a literal can be a value of.</summary>
internal static class LiteralTypes
{
    // C# reads a whole number as an integer type and one with a fraction as a double.
    public static GoodbType OfComputed(string text) =>
        text.Contains(".") ? GoodbType.Double : NaturalType(text);

    public static GoodbType? OfText(string text, GoodbType? expected, bool databaseParsesText)
    {
        if (expected is not { } type)
        {
            return GoodbType.String;
        }

        var fits =
            type.IsJson
            || type.Name == "String"
            || (type.Name == "Char" && text.Length == 1)
            || (databaseParsesText && DatabaseReads(text, type));

        return fits ? type : null;
    }

    // A DateTime has to say which instant it is and a LocalDateTime must not; the database reads the other forms.
    private static bool DatabaseReads(string text, GoodbType type) =>
        type.Name switch
        {
            "DateTime" => InstantLiteral.TryParse(text, out _),
            "LocalDateTime" => LocalDateTimeLiteral.TryParse(text, out _),
            "Uuid" => UuidLiteral.TryParse(text, out _),
            "Date" => DateLiteral.TryParse(text, out _),
            "Time" => TimeLiteral.TryParse(text, out _),
            _ => type.IsTemporal,
        };

    public static GoodbType? OfNumber(string text, GoodbType? expected)
    {
        var type = expected ?? NaturalType(text);

        return type.IsNumeric && Fits(text, type) ? type : null;
    }

    private static GoodbType NaturalType(string text) =>
        Fits(text, GoodbType.Int) ? GoodbType.Int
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
