using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Changes;

/// <summary>
/// The rows that a data statement of a migration writes (031): the statement that the planner of a mutation gives, and
/// the constants that it would bind.
/// </summary>
internal sealed class WriteRows : DatabaseChange
{
    private readonly TableRef _table;

    public WriteRows(SqlStatement statement, IReadOnlyList<SqlBind> binds)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(binds);

        // What the mutation would give back is not asked for: a data statement gives no rows.
        (Statement, _table) = statement switch
        {
            InsertStatement x => (x with { Returning = null }, x.Table),
            UpdateStatement x => (x, x.Table),
            DeleteStatement x => ((SqlStatement)x, x.Table),
            _ => throw new ArgumentException(
                $"Not a data statement: {statement.GetType().Name}",
                nameof(statement)
            ),
        };

        Binds = binds;
    }

    public SqlStatement Statement { get; }

    /// <summary>The value of each parameter of the statement, the first one that of parameter 1.</summary>
    public IReadOnlyList<SqlBind> Binds { get; }

    /// <summary>The forced tables that the statement reads or writes, whose <c>FORCE</c> is lifted around it (082).</summary>
    public IReadOnlyList<TableRef> ForcedTables { get; init; } = [];

    public override bool TouchesRows => true;

    public override IEnumerable<string> Schemas => _table.Schema is { } schema ? [schema] : [];
}
