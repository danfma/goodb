using System;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Writes what sends a <c>refresh</c> (099) for the databases that keep the rows of a view alone: elsewhere the rows are
/// always the present ones, and nothing is sent.
/// </summary>
internal static class SentRefresh
{
    private const string DialectIdType = "global::Goodb.Abstractions.Providers.DialectId";

    /// <summary>Whether a database of the project is sent one.</summary>
    public static bool IsEver(SourceWriter w) => w.Renderers.Any(x => x.KeepsRowsOfViews);

    /// <summary>Writes <paramref name="send"/> so that it runs on those databases.</summary>
    public static void Write(SourceWriter w, Action send)
    {
        var keeping = w.Renderers.Where(x => x.KeepsRowsOfViews).ToList();

        if (keeping.Count == w.Renderers.Count)
        {
            send();

            return;
        }

        if (keeping.Count == 0)
        {
            return;
        }

        w.Open($"if ({string.Join(" || ", keeping.Select(IsOf))})");
        send();
        w.Close();
    }

    /// <summary>Ends the method of a mutation that sends nothing, which awaits nothing else.</summary>
    public static void WriteNothing(SourceWriter w) =>
        w.Line(
            "await global::System.Threading.Tasks.ValueTask.CompletedTask.ConfigureAwait(false);"
        );

    /// <summary>The condition that the session is of the database.</summary>
    public static string IsOf(ISqlDialectRenderer renderer) =>
        $"{UnitWriter.SessionName}.Dialect == {DialectIdType}.{renderer.EnumMember}";
}
