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

    public static void Write(SourceWriter writer, IReadOnlyList<SharedPartCheck> checks)
    {
        foreach (var check in checks)
        {
            var name = check.Name;

            writer.Open($"if ({Compared(writer, check)})");

            writer.Line(
                $"throw new {MismatchException}({Literal(name.Entity)}, {Literal(name.Reference)}, {Literal(name.Member)});"
            );

            writer.Close();
        }
    }

    // The part of a key that is missing (052) is not compared.
    private static string Compared(SourceWriter writer, SharedPartCheck check)
    {
        var claimed = BoundExpression.Of(check.Claimed);

        if (check.Claimed.Input is not ParameterInput { MayBeMissing: true })
        {
            return Differs(check, claimed);
        }

        // What a pattern declares stays in the scope of the method, which checks before and between its statements.
        var present = writer.Local("__claimed");

        return $"{claimed} is {{ }} {present} && {Differs(check, present)}";
    }

    // Two values differ when the database would hold two: a date and time to the microsecond.
    private static string Differs(SharedPartCheck check, string claimed)
    {
        var held = BoundExpression.Of(check.Held);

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
