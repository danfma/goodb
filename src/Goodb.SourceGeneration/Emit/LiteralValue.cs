using System;
using System.Globalization;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// Writes a constant of a unit as the C# value of its type that the generated code binds, so that it reaches each database
/// as a parameter of the type does.
/// A <c>LocalDateTime</c> is its <c>DateTime</c>: what binds it says which it is.
/// </summary>
internal static class LiteralValue
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The C# expression of <paramref name="constant"/>, a value of <paramref name="type"/>.</summary>
    public static string Of(ConstantInput constant, GoodbType type) =>
        constant switch
        {
            TextConstant x => SymbolDisplay.FormatLiteral(x.Text, quote: true),
            CharConstant x => SymbolDisplay.FormatLiteral(x.Value, quote: true),
            NumberConstant x => Number(x.Text, type),
            BooleanConstant x => x.Value ? "true" : "false",
            UuidConstant x => $"new global::System.Guid(\"{x.Value:D}\")",
            InstantConstant x =>
                $"new global::System.DateTime({x.Ticks.ToString(Invariant)}L, global::System.DateTimeKind.Utc)",
            LocalDateTimeConstant x =>
                $"new global::System.DateTime({x.Ticks.ToString(Invariant)}L)",
            DateConstant { Value: var date } =>
                $"new global::System.DateOnly({date.Year.ToString(Invariant)}, {date.Month.ToString(Invariant)}, {date.Day.ToString(Invariant)})",
            TimeConstant x => $"new global::System.TimeOnly({x.Ticks.ToString(Invariant)}L)",
            _ => throw new NotSupportedException($"Unknown constant: {constant}"),
        };

    private static string Number(string text, GoodbType type) =>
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
}
