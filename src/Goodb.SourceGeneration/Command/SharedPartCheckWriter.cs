using System.Collections.Generic;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Command;

/// <summary>Writes the comparisons of shared parts that the generated method makes itself (040).</summary>
internal static class SharedPartCheckWriter
{
    private const string MismatchException =
        "global::Goodb.Abstractions.Sessions.SharedPartMismatchException";
    private const string Instant = "global::Goodb.Abstractions.Mapping.UtcInstant";

    public static void Write(
        SourceWriter writer,
        IReadOnlyList<SharedPartCheck> checks,
        ConvertedValues converted
    )
    {
        foreach (var check in checks)
        {
            var name = check.Name;

            writer.Open($"if ({Differs(check, converted)})");

            writer.Line(
                $"throw new {MismatchException}({Literal(name.Entity)}, {Literal(name.Reference)}, {Literal(name.Member)});"
            );

            writer.Close();
        }
    }

    // Two values differ when the database would hold two: a date and time to the microsecond.
    private static string Differs(SharedPartCheck check, ConvertedValues converted)
    {
        var claimed = BoundExpression.Of(check.Claimed, converted);
        var held = BoundExpression.Of(check.Held, converted);

        return check.Claimed.Type.Name switch
        {
            "DateTime" => $"{Instant}.From({claimed}) != {Instant}.From({held})",
            "Time" => $"{Microseconds(claimed)} != {Microseconds(held)}",
            // NaN is one value to PostgreSQL.
            "Float" or "Double" => $"!{claimed}.Equals({held})",
            _ => $"{claimed} != {held}",
        };
    }

    private static string Microseconds(string time) =>
        $"{time}.Ticks / global::System.TimeSpan.TicksPerMicrosecond";

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);
}
