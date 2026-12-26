using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// A statement that PostgreSQL gets as it is written. Npgsql splits and rewrites the text of a command without a
/// parameter, and misreads a <c>BEGIN ATOMIC</c> function; with a positional one it sends the text as it is. The
/// parameter is not referred to, and PostgreSQL takes exactly one statement with it.
/// <para>
/// A statement that asks for a value with a <c>$1</c> would take that of the parameter in silence. It is sent with no
/// parameter, so that the server refuses it; it is one statement, and no routine, so the driver does not split it.
/// </para>
/// <para>It takes as long as it needs: an index of a large table outlasts what a driver waits by default.</para>
/// </summary>
internal static class PostgreSqlVerbatimStatement
{
    public static PreparedStatement Of(string sql) =>
        SqlBlockScanner.RefersToACallerParameter(sql)
            ? new PreparedStatement(sql) { MayTakeLong = true }
            : new PreparedStatement(sql, static x => x.Write(1, 0)) { MayTakeLong = true };
}
