using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Changes;

/// <summary>A <c>sql</c> block: its body runs as it is written, on the databases it names.</summary>
internal sealed class RunSql : DatabaseChange
{
    public RunSql(SqlDialects dialects, string body)
    {
        ArgumentNullException.ThrowIfNull(body);

        if (dialects is 0)
        {
            throw new ArgumentException("A 'sql' block names no database.");
        }

        Dialects = dialects;

        // Refuses what no migration can run: an unclosed block, or a statement of its own that ends a transaction.
        PostgreSqlStatements = dialects.HasFlag(SqlDialects.PostgreSql)
            ? SqlBlockScanner.Statements(body, SqlDialects.PostgreSql)
            : [];
    }

    public SqlDialects Dialects { get; }

    /// <summary>The statements that PostgreSQL runs, each as written; none for a block of another database.</summary>
    public IReadOnlyList<string> PostgreSqlStatements { get; }
}
