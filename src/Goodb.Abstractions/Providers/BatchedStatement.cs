using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>
/// One statement of a <see cref="StatementBatch"/> (053) as a provider holds it, which takes its answer: a provider
/// hands it its row, when it reads one and there is one, and then answers it. What the application holds of it,
/// <see cref="BatchedRow{TRow}"/> and <see cref="BatchedCount"/>, only gives the result.
/// </summary>
public abstract class BatchedStatement
{
    private protected BatchedStatement(PreparedStatement statement)
    {
        // Nothing is left to the role until the session that runs the batch admits it.
        Statement = new AdmittedStatement(statement, []);
    }

    /// <summary>The statement to run.</summary>
    public AdmittedStatement Statement { get; private set; }

    /// <summary>Whether a row of the statement is read; if not, only how many rows it changed is counted.</summary>
    public abstract bool ReadsRow { get; }

    /// <summary>Whether every row of the statement is read (080); otherwise only the first row is taken.</summary>
    public virtual bool ReadsAllRows => false;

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

    /// <summary>Says that the statement ran.</summary>
    /// <param name="rowsAffected">The rows it changed, or the rows that were read.</param>
    public void Answer(int rowsAffected)
    {
        RowsAffected = rowsAffected;
        IsAnswered = true;
    }

    // What the session that runs the batch admitted it with, from the values that it holds; what another one said before
    // is dropped.
    internal void Admit(IReadOnlyList<TableLeftToRole> tablesLeftToRole) =>
        Statement = new AdmittedStatement(Statement.Prepared, tablesLeftToRole);
}
