using System;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>Uuid</c> written in GoodbQL.</summary>
internal static class UuidLiteral
{
    public static bool TryParse(string text, out Guid value) => Guid.TryParse(text, out value);

    /// <summary>
    /// The literal in a constraint, in the text SQLite stores a key in: upper case, with hyphens. PostgreSQL reads any
    /// case.
    /// </summary>
    public static string Sql(Guid value) => "'" + value.ToString("D").ToUpperInvariant() + "'";
}
