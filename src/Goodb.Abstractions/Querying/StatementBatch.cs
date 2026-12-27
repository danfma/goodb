namespace Goodb.Abstractions.Querying;

/// <summary>
/// Statements that need nothing from the database between them, so that they can travel together (053). They run in
/// the order added, and after one that fails none is kept. Generated units build one; it runs once,
/// save where it was refused before anything ran. After another failure, build a new one: outside a transaction, what the
/// statements wrote may have been kept.
/// </summary>
public sealed class StatementBatch
{
    private readonly List<BatchedStatement> _statements = [];

    /// <summary>The statements, in the order they run.</summary>
    public IReadOnlyList<BatchedStatement> Statements => _statements;

    /// <summary>Adds a statement whose first row is read.</summary>
    /// <typeparam name="TRow">The type of the row.</typeparam>
    /// <param name="statement">The statement.</param>
    /// <param name="materialize">The generated row materializer.</param>
    /// <param name="mayGiveNoRow">
    /// Whether no row is an answer; if not, the call that runs the batch fails. A database that commits a batch by
    /// itself has then committed it, outside a transaction.
    /// </param>
    /// <returns>What holds the row once the batch ran.</returns>
    public BatchedRow<TRow> AddRow<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        bool mayGiveNoRow = false
    )
    {
        var row = new BatchedRow<TRow>(statement, materialize, mayGiveNoRow);
        _statements.Add(row);

        return row;
    }

    /// <summary>Adds a statement whose changed rows are counted.</summary>
    /// <param name="statement">The statement.</param>
    /// <returns>What holds the count once the batch ran.</returns>
    public BatchedCount AddCount(PreparedStatement statement)
    {
        var count = new BatchedCount(statement);
        _statements.Add(count);

        return count;
    }
}
