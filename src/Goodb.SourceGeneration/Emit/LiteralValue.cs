using System;
using System.Globalization;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// Writes a literal of a unit as the C# value of its type that the generated code binds, so that it reaches each database
/// as a parameter of the type does. It is converted at build time. Which literal is a value of which type is the
/// <see cref="Expressions.LiteralTypes"/>' to say: what is written here has passed it.
/// A <c>LocalDateTime</c> is its <c>DateTime</c>: what binds it says which it is.
/// </summary>
internal static class LiteralValue
{
    private const NumberStyles Real = NumberStyles.Float;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The C# expression of a literal that a member of <paramref name="dslType"/> is assigned.</summary>
    public static string ToCSharp(string dslType, CommandValue literal)
    {
        var text = literal.Text;

        return dslType switch
        {
            "Byte" => "(byte)" + byte.Parse(text, Invariant).ToString(Invariant),
            "Short" => "(short)" + short.Parse(text, Invariant).ToString(Invariant),
            "Int" => int.Parse(text, Invariant).ToString(Invariant),
            "Long" => long.Parse(text, Invariant).ToString(Invariant) + "L",
            "Float" => float.Parse(text, Real, Invariant).ToString("R", Invariant) + "f",
            "Double" => double.Parse(text, Real, Invariant).ToString("R", Invariant) + "d",
            // In quotes or not.
            "Decimal" => decimal.Parse(text, Real, Invariant).ToString(Invariant) + "m",
            _ => OfText(dslType, text),
        };
    }

    /// <summary>The C# expression of a quoted value.</summary>
    public static string OfText(string dslType, string text) =>
        dslType switch
        {
            "String" or "Json" or "JsonText" => SymbolDisplay.FormatLiteral(text, quote: true),
            "Char" => SymbolDisplay.FormatLiteral(text[0], quote: true),
            "Uuid" => OfUuid(text),
            "DateTime" => OfInstant(text),
            "LocalDateTime" => OfLocalDateTime(text),
            "Date" => OfDate(text),
            "Time" => OfTime(text),
            _ => throw Unwritable(dslType, text),
        };

    private static string OfUuid(string text) =>
        UuidLiteral.TryParse(text, out var id)
            ? $"new global::System.Guid(\"{id:D}\")"
            : throw Unwritable("Uuid", text);

    private static string OfInstant(string text) =>
        InstantLiteral.TryParse(text, out var ticks)
            ? $"new global::System.DateTime({ticks.ToString(Invariant)}L, global::System.DateTimeKind.Utc)"
            : throw Unwritable("DateTime", text);

    private static string OfLocalDateTime(string text) =>
        LocalDateTimeLiteral.TryParse(text, out var ticks)
            ? $"new global::System.DateTime({ticks.ToString(Invariant)}L)"
            : throw Unwritable("LocalDateTime", text);

    private static string OfDate(string text) =>
        DateLiteral.TryParse(text, out var date)
            ? $"new global::System.DateOnly({date.Year.ToString(Invariant)}, {date.Month.ToString(Invariant)}, {date.Day.ToString(Invariant)})"
            : throw Unwritable("Date", text);

    private static string OfTime(string text) =>
        TimeLiteral.TryParse(text, out var ticks)
            ? $"new global::System.TimeOnly({ticks.ToString(Invariant)}L)"
            : throw Unwritable("Time", text);

    // A literal that was not checked: a defect of the generator, which must not be written as some other value.
    private static InvalidOperationException Unwritable(string dslType, string text) =>
        new($"'{text}' was to be written as a {dslType}, which it is not.");
}
