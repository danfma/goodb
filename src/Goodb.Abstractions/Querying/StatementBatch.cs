using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Querying;

/// <summary>
/// Statements that need nothing from the database between them, so that they can travel together (053). They run in
/// the order added, and after one that fails none is kept. Generated units build one. It is sent once, whatever the
/// answer: outside a transaction, what its statements wrote may have been kept. A session that refuses it before
/// sending it, as for a policy that its values do not hold, leaves it to be run. A refusal of the provider or of the
/// database counts as sent, also when no statement ran: the values of the application (067), the role (065).
/// Once a call took it to be sent it takes no statement, so that none goes that no session admitted.
/// </summary>
public sealed class StatementBatch
{
    private readonly List<BatchedStatement> _statements = [];

    private BatchState _state;

    // For the session that runs the batch: the statements, in the order they run.
    internal IReadOnlyList<BatchedStatement> Statements => _statements;

    /// <summary>Adds a statement whose first row is read.</summary>
    /// <typeparam name="TRow">The type of the row.</typeparam>
    /// <param name="statement">The statement.</param>
    /// <param name="materialize">The generated row materializer.</param>
    /// <param name="mayGiveNoRow">
    /// Whether no row is an answer; if not, the call that runs the batch fails. A database that commits a batch by
    /// itself has then committed it, outside a transaction.
    /// </param>
    /// <returns>What gives the row once the batch ran.</returns>
    /// <exception cref="InvalidOperationException">The batch was sent, or a call is sending it or adding to it.</exception>
    public BatchedRow<TRow> AddRow<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        bool mayGiveNoRow = false
    )
    {
        ArgumentNullException.ThrowIfNull(statement);

        var row = new RowStatement<TRow>(statement, materialize, mayGiveNoRow);
        Add(row);

        return new BatchedRow<TRow>(row);
    }

    /// <summary>Adds a statement whose rows are all read into a list once the batch runs (080).</summary>
    /// <typeparam name="TRow">The type of each row.</typeparam>
    /// <param name="statement">The statement.</param>
    /// <param name="materialize">The generated row materializer.</param>
    /// <param name="capacity">Optional initial capacity of the list.</param>
    /// <returns>The list that holds the rows once the batch ran.</returns>
    /// <exception cref="InvalidOperationException">The batch was sent, or a call is sending it or adding to it.</exception>
    public IReadOnlyList<TRow> AddRows<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        int capacity = 0
    )
    {
        ArgumentNullException.ThrowIfNull(statement);

        var rows = new RowsStatement<TRow>(statement, materialize, capacity);
        Add(rows);

        return rows.Rows;
    }

    /// <summary>Adds a statement whose changed rows are counted.</summary>
    /// <param name="statement">The statement.</param>
    /// <returns>What gives the count once the batch ran.</returns>
    /// <exception cref="InvalidOperationException">The batch was sent, or a call is sending it or adding to it.</exception>
    public BatchedCount AddCount(PreparedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        var count = new CountStatement(statement);
        Add(count);

        return new BatchedCount(count);
    }

    // Takes the batch for one call, before the session changes anything of it: two sessions may be given the same one.
    internal BatchClaim Claim()
    {
        TakeFromOpen(BatchState.Claimed);

        return new BatchClaim(this);
    }

    internal void MarkSent() => Interlocked.Exchange(ref _state, BatchState.Sent);

    // A call that ends without having sent it leaves it to be run.
    internal void Release() =>
        Interlocked.CompareExchange(ref _state, BatchState.Open, BatchState.Claimed);

    // The batch is held while the statement is added, so that no call takes it between the check and the addition.
    private void Add(BatchedStatement statement)
    {
        TakeFromOpen(BatchState.Adding);

        try
        {
            _statements.Add(statement);
        }
        finally
        {
            Interlocked.Exchange(ref _state, BatchState.Open);
        }
    }

    private void TakeFromOpen(BatchState next)
    {
        var found = Interlocked.CompareExchange(ref _state, next, BatchState.Open);

        if (found != BatchState.Open)
        {
            throw Refusal(found);
        }
    }

    private static InvalidOperationException Refusal(BatchState found) =>
        new(
            found == BatchState.Adding
                ? "Another call is adding a statement to the batch, which one call at a time does."
                : "The batch has already been sent, or another call is sending it. What it wrote may have been kept: "
                    + "build a new one."
        );

    private enum BatchState
    {
        Open,
        Adding,
        Claimed,
        Sent,
    }
}
