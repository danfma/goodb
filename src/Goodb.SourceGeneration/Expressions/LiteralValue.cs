using System.Globalization;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A literal of a unit, as the C# value of its type that the generated code binds, so that it reaches each database as a
/// parameter of the type does. It is converted at build time, so a literal that is not of the type never reaches one.
/// A <c>LocalDateTime</c> is its <c>DateTime</c>: what binds it says which it is (<see cref="ValueConversion"/>).
/// </summary>
internal static class LiteralValue
{
    private const NumberStyles Real =
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private const NumberStyles SignedNumber =
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    /// <summary>The C# expression, or null when the literal is not a value of <paramref name="dslType"/>.</summary>
    public static string? ToCSharp(string dslType, CommandValue literal)
    {
        var text = literal.Text;
        var isText = literal.Kind == CommandValueKind.StringLiteral;

        return dslType switch
        {
            "Decimal" => OfDecimal(text),
            "Byte" or "Short" or "Int" or "Long" or "Float" or "Double" => isText
                ? null
                : OfNumber(dslType, text),
            _ => isText ? OfText(dslType, text) : null,
        };
    }

    /// <summary>The C# expression of a quoted value, or null when the text is not a value of the type.</summary>
    public static string? OfText(string dslType, string text) =>
        dslType switch
        {
            "String" => SymbolDisplay.FormatLiteral(text, quote: true),
            "Char" => text.Length == 1 ? SymbolDisplay.FormatLiteral(text[0], quote: true) : null,
            "Uuid" => OfUuid(text),
            "DateTime" => OfInstant(text),
            "LocalDateTime" => OfLocalDateTime(text),
            "Date" => OfDate(text),
            "Time" => OfTime(text),
            "Json" or "JsonText" => JsonDocumentText.IsValid(text)
                ? SymbolDisplay.FormatLiteral(text, quote: true)
                : null,
            _ => null,
        };

    private static string? OfNumber(string dslType, string text) =>
        dslType switch
        {
            "Byte" => byte.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var x)
                ? "(byte)" + x.ToString(Invariant)
                : null,
            "Short" => short.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var x)
                ? "(short)" + x.ToString(Invariant)
                : null,
            "Int" => int.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var x)
                ? x.ToString(Invariant)
                : null,
            "Long" => long.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var x)
                ? x.ToString(Invariant) + "L"
                : null,
            "Float" => float.TryParse(text, Real, Invariant, out var x) && !float.IsInfinity(x)
                ? x.ToString("R", Invariant) + "f"
                : null,
            _ => double.TryParse(text, Real, Invariant, out var x) && !double.IsInfinity(x)
                ? x.ToString("R", Invariant) + "d"
                : null,
        };

    private static string? OfDecimal(string text) =>
        DecimalLiteral.TryParse(text, out var number) ? number.ToString(Invariant) + "m" : null;

    private static string? OfUuid(string text) =>
        UuidLiteral.TryParse(text, out var id) ? $"new global::System.Guid(\"{id:D}\")" : null;

    private static string? OfInstant(string text) =>
        InstantLiteral.TryParse(text, out var ticks)
            ? $"new global::System.DateTime({ticks.ToString(Invariant)}L, global::System.DateTimeKind.Utc)"
            : null;

    private static string? OfLocalDateTime(string text) =>
        LocalDateTimeLiteral.TryParse(text, out var ticks)
            ? $"new global::System.DateTime({ticks.ToString(Invariant)}L)"
            : null;

    private static string? OfDate(string text) =>
        DateLiteral.TryParse(text, out var date)
            ? $"new global::System.DateOnly({date.Year.ToString(Invariant)}, {date.Month.ToString(Invariant)}, {date.Day.ToString(Invariant)})"
            : null;

    private static string? OfTime(string text) =>
        TimeLiteral.TryParse(text, out var ticks)
            ? $"new global::System.TimeOnly({ticks.ToString(Invariant)}L)"
            : null;
}
