using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Querying;

/// <summary>The count of a statement of a batch. It only gives the result; <see cref="StatementBatch"/> makes it.</summary>
public readonly struct BatchedCount
{
    private readonly BatchedStatement? _statement;

    internal BatchedCount(BatchedStatement statement) => _statement = statement;

    /// <summary>The rows that the statement changed, once the batch ran; zero before.</summary>
    /// <exception cref="InvalidOperationException">This is the default of the struct, which no batch gave.</exception>
    public int RowsAffected => Statement.RowsAffected;

    private BatchedStatement Statement =>
        _statement
        ?? throw new InvalidOperationException(
            "This BatchedCount is the default of the struct: take the one that StatementBatch.AddCount returns."
        );
}
