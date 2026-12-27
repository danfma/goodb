using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Querying;

/// <summary>The row of a statement of a batch. It only gives the result; <see cref="StatementBatch"/> makes it.</summary>
/// <typeparam name="TRow">The type of the row.</typeparam>
public readonly struct BatchedRow<TRow>
{
    private readonly RowStatement<TRow>? _statement;

    internal BatchedRow(RowStatement<TRow> statement) => _statement = statement;

    /// <summary>The row, once the batch ran; the default of the type where there was none.</summary>
    /// <exception cref="InvalidOperationException">This is the default of the struct, which no batch gave.</exception>
    public TRow Value => Statement.Row;

    /// <summary>One where there was a row, zero where there was none and before the batch ran.</summary>
    /// <exception cref="InvalidOperationException">This is the default of the struct, which no batch gave.</exception>
    public int RowsAffected => Statement.RowsAffected;

    private RowStatement<TRow> Statement =>
        _statement
        ?? throw new InvalidOperationException(
            "This BatchedRow is the default of the struct: take the one that StatementBatch.AddRow returns."
        );
}
