using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Writes what refuses, before anything is sent, a mutation that takes a lock of a transaction where there is none (110).
/// PostgreSQL alone has such a lock: another database calls what the application registered by its name.
/// </summary>
internal static class RequiredTransaction
{
    public static void Write(SourceWriter w)
    {
        if (!w.Renderers.Any(x => x is PostgreSqlRenderer))
        {
            return;
        }

        const string required = $"{UnitWriter.SessionName}.RequireTransactionForLock();";

        if (w.Renderers.Count == 1)
        {
            w.Line(required);

            return;
        }

        w.Open($"if ({SessionDialect.Is(PostgreSqlRenderer.Instance)})");
        w.Line(required);
        w.Close();
    }
}
