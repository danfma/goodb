using Goodb.Abstractions.Providers;
using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The statements of one migration as they run on a session, and the SQL that the history keeps of them. Who applies a
/// migration and who proves that its file still says the same both run them here, so that the two write the same SQL.
/// </summary>
internal sealed class MigrationStatements(IDbSession session, IStatementExecution execution)
{
    private readonly List<string> _ran = [];
    private readonly List<AffectedRows> _rows = [];

    /// <summary>The statement that runs, or that failed; null between two of them.</summary>
    public ChangeSql? Running { get; private set; }

    /// <summary>The rows of the data statements that ran, in their order.</summary>
    public IReadOnlyList<AffectedRows> Rows => _rows;

    /// <summary>Whether the database made of one something else than its text, so that <see cref="Sql"/> says it.</summary>
    public bool IsRewritten { get; private set; }

    /// <summary>The SQL of those that ran, as the history keeps it.</summary>
    public string Sql => string.Join('\n', _ran);

    /// <exception cref="StatementRefusedException">The database holds what the statement must not meet.</exception>
    public async ValueTask RunAsync(ChangeSql statement, CancellationToken cancellationToken)
    {
        Running = statement;

        var told = await execution
            .ExecuteAsync(session, statement, cancellationToken)
            .ConfigureAwait(false);

        var said = told.Rewritten;
        IsRewritten |= said is not null;

        // Nothing ran for a constraint that is removed if it is there, and is not.
        if (said != string.Empty)
        {
            _ran.Add(said is null ? statement.Terminated : said + ";");
        }

        if (told.Rows is { } count)
        {
            _rows.Add(new AffectedRows(statement.Source, count));
        }

        Running = null;
    }
}
