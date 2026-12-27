namespace Goodb.Abstractions.Querying;

/// <summary>A statement of a batch whose first row is read, held without boxing.</summary>
/// <typeparam name="TRow">The type of the row.</typeparam>
public sealed class BatchedRow<TRow> : BatchedStatement
{
    private readonly RowMaterializer<TRow> _materialize;
    private readonly bool _mayGiveNoRow;

    private bool _hasRow;

    internal BatchedRow(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        bool mayGiveNoRow
    )
        : base(statement)
    {
        ArgumentNullException.ThrowIfNull(materialize);

        _materialize = materialize;
        _mayGiveNoRow = mayGiveNoRow;
    }

    /// <summary>The row, once the batch ran; the default of the type where there was none.</summary>
    public TRow Value { get; private set; } = default!;

    /// <inheritdoc/>
    public override bool ReadsRow => true;

    /// <inheritdoc/>
    public override bool LacksRow => IsAnswered && !_hasRow && !_mayGiveNoRow;

    /// <inheritdoc/>
    public override bool Read(IFieldReader reader)
    {
        Value = _materialize(reader);
        _hasRow = true;

        return true;
    }
}
