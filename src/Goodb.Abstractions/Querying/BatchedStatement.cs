namespace Goodb.Abstractions.Querying;

/// <summary>
/// One statement of a <see cref="StatementBatch"/> (053) and what it gave. A provider hands it its row, when it reads
/// one and there is one, and then answers it.
/// </summary>
public abstract class BatchedStatement
{
    private readonly PreparedStatement _built;

    private protected BatchedStatement(PreparedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        _built = statement;
        Statement = statement;
    }

    /// <summary>The statement to run.</summary>
    public PreparedStatement Statement { get; private set; }

    /// <summary>Whether a row of the statement is read; if not, only how many rows it changed is counted.</summary>
    public abstract bool ReadsRow { get; }

    /// <summary>The rows that the statement changed, or gave where one is read. Zero until it is answered.</summary>
    public int RowsAffected { get; private set; }

    /// <summary>Whether the database has answered the statement.</summary>
    public bool IsAnswered { get; private set; }

    /// <summary>Whether the statement was answered without the row that it has to give.</summary>
    public virtual bool LacksRow => false;

    /// <summary>Materializes the first row of a statement that <see cref="ReadsRow"/>.</summary>
    /// <param name="reader">The reader at that row.</param>
    /// <returns><see langword="true"/>, so that it can serve as the materializer of a query.</returns>
    /// <exception cref="InvalidOperationException">The statement reads no row.</exception>
    public virtual bool Read(IFieldReader reader) =>
        throw new InvalidOperationException("The statement reads no row.");

    /// <summary>
    /// Sets what the role of the connection has to be asked for before the statement runs (065). The session that
    /// runs the batch says it, from the values that it holds; what another one said before is dropped.
    /// </summary>
    /// <param name="tables">The tables of <see cref="PreparedStatement.TablesLeftToRole"/>, or none.</param>
    public void LeaveToRole(IReadOnlyList<TableLeftToRole> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);

        Statement = tables.Count == 0 ? _built : _built.LeavingToRole(tables);
    }

    /// <summary>Says that the statement ran.</summary>
    /// <param name="rowsAffected">The rows it changed, or the rows that were read.</param>
    public void Answer(int rowsAffected)
    {
        RowsAffected = rowsAffected;
        IsAnswered = true;
    }
}
