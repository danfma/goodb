using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Command;

/// <summary>Asks in a generated method which database its session is of.</summary>
internal static class SessionDialect
{
    private const string DialectIdType = "global::Goodb.Abstractions.Providers.DialectId";

    /// <summary>The condition that the session is of the database.</summary>
    public static string Is(ISqlDialectRenderer renderer) =>
        $"{UnitWriter.SessionName}.Dialect == {DialectIdType}.{renderer.EnumMember}";
}
