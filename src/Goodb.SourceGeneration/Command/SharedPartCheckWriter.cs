using System.Collections.Generic;
using System.Linq;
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

    /// <summary>The comparisons that are made before anything is sent.</summary>
    public static void Write(SourceWriter writer, IReadOnlyList<SharedPartCheck> checks)
    {
        foreach (var check in checks.Where(x => !x.IsOfItems))
        {
            WriteOne(writer, check, listParameter: null);
        }

        // The items are looked at once, whatever is compared of each (055).
        foreach (var ofList in checks.Where(x => x.IsOfItems).GroupBy(ListOf))
        {
            ItemLoop.Open(writer, ofList.Key);

            foreach (var check in ofList)
            {
                WriteOne(writer, check, ofList.Key);
            }

            writer.Close();
        }
    }

    /// <summary>
    /// The comparisons of what a statement gave. What it wrote is part of a mutation that throws, for a mismatch or for a
    /// converter that fails (045), so the transaction of the session is not to be committed (070).
    /// </summary>
    public static void WriteAfterAStatement(
        SourceWriter writer,
        IReadOnlyList<SharedPartCheck> checks
    )
    {
        if (checks.Count == 0)
        {
            return;
        }

        writer.Open("try");
        Write(writer, checks);
        writer.Close();
        writer.Open("catch");
        writer.Line($"{UnitWriter.SessionName}.ForbidCommit();");
        writer.Line("throw;");
        writer.Close();
    }

    private static void WriteOne(SourceWriter writer, SharedPartCheck check, string? listParameter)
    {
        var name = check.Name;

        var location = listParameter is null
            ? string.Empty
            : $", {ItemLoop.Position}, nameof({MethodScope.Identifier(listParameter)})";

        writer.Open($"if ({Compared(writer, check)})");

        writer.Line(
            $"throw new {MismatchException}({Literal(name.Entity)}, {Literal(name.Reference)}, {Literal(name.Member)}{location});"
        );

        writer.Close();
    }

    private static string ListOf(SharedPartCheck check) =>
        ((check.Claimed.Input as RowColumnInput) ?? (RowColumnInput)check.Held.Input).Parameter;

    // The part of a key that is missing (052) is not compared.
    private static string Compared(SourceWriter writer, SharedPartCheck check)
    {
        var claimed = BoundExpression.OfItem(check.Claimed, ItemLoop.Item);

        if (!check.ClaimMayBeMissing)
        {
            return Differs(check, claimed);
        }

        // What a pattern declares may stay in the scope of the method, which checks before and between its statements.
        var present = writer.Local("__claimed");

        return $"{claimed} is {{ }} {present} && {Differs(check, present)}";
    }

    // Two values differ when the database would hold two: a date and time to the microsecond.
    private static string Differs(SharedPartCheck check, string claimed)
    {
        var held = BoundExpression.OfItem(check.Held, ItemLoop.Item);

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
