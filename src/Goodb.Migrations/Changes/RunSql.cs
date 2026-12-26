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
        Body = body;

        // Refuses what no migration can run: an unclosed block, or a statement of its own that ends a transaction.
        foreach (var dialect in new[] { SqlDialects.PostgreSql, SqlDialects.Sqlite })
        {
            _ = StatementsFor(dialect);
        }
    }

    public SqlDialects Dialects { get; }

    public string Body { get; }

    // What the block does is not read.
    public override IEnumerable<string> Schemas => [];

    /// <summary>The statements that one database runs, each as written; none for a block of another one.</summary>
    public IReadOnlyList<string> StatementsFor(SqlDialects dialect) =>
        Dialects.HasFlag(dialect) ? SqlBlockScanner.Statements(Body, dialect) : [];
}
