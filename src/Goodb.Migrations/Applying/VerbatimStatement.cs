using Goodb.Abstractions.Querying;

namespace Goodb.Migrations.Applying;

/// <summary>
/// A statement that PostgreSQL gets as it is written. Npgsql splits and rewrites the text of a command without a
/// parameter, and misreads a <c>BEGIN ATOMIC</c> function; with a positional one it sends the text as it is. The
/// parameter is not referred to, and PostgreSQL takes exactly one statement with it.
/// </summary>
internal static class VerbatimStatement
{
    public static PreparedStatement Of(string sql) => new(sql, static x => x.Write(1, 0));
}
