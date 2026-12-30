using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>The one table of the types that <c>as</c> goes between, outside of a <c>Json</c> (092).</summary>
internal static class ValueCasts
{
    private static readonly string[] ReadFromText =
    [
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Uuid",
        "Bool",
        "Date",
    ];

    /// <summary>The types of the language that a value of another one may be cast to.</summary>
    public static IEnumerable<string> Targets => [.. ReadFromText, "String"];

    /// <summary>Whether a cast gives null for a value that is there: for a text that is no value of the type.</summary>
    public static bool MayGiveNull(GoodbType from, GoodbType to) =>
        from == GoodbType.String && to != GoodbType.String;

    /// <summary>
    /// Why no cast goes from a type to another one, with what to write instead, or null where one does.
    /// </summary>
    public static string? Refusal(GoodbType from, GoodbType to)
    {
        if (from.IsNumeric && to.IsNumeric)
        {
            return NumberRefusal(from, to);
        }

        if (to == GoodbType.String)
        {
            return TextRefusal(from);
        }

        if (from == GoodbType.String)
        {
            return ReadFromText.Contains(to.Name)
                ? null
                : $"a String is read as one of {string.Join(", ", ReadFromText)}";
        }

        return from == GoodbType.DateTime && to.Name == "Date"
            ? "the day of an instant depends on the time zone; write '(… in zone \"America/Sao_Paulo\").date', with the "
                + "zone whose day it is"
            : "no value of the one is a value of the other; a number is cast to a wider one, a Short, an Int, a Long "
                + "or a Uuid to String, a String to what it writes, and a scalar to its base and back";
    }

    private static string? NumberRefusal(GoodbType from, GoodbType to)
    {
        if (!from.ConvertsTo(to))
        {
            return $"it may lose something, since a {to} does not hold every {from}; keep the {from}, or convert it "
                + "in C#, where you say how it is rounded";
        }

        // An Int is no exact Float, nor a Long a Float or a Double.
        return to.IsReal && from.NeedsConversionToCompareAs(to)
            ? $"it may lose something, since a {to} does not hold every {from}; write "
                + (from == GoodbType.Int ? "'as Double' or 'as Decimal'" : "'as Decimal'")
            : null;
    }

    private static string? TextRefusal(GoodbType from) =>
        from.Name switch
        {
            "Short" or "Int" or "Long" or "Uuid" => null,
            "Byte" => "write '(… as Int) as String'",
            "Decimal" or "Float" or "Double" =>
                "the two databases do not write the same digits; select the number, and write it as a text in C#",
            _ =>
                $"only a Short, an Int, a Long or a Uuid is written as a text; select the {from}, and write it in C#",
        };
}
