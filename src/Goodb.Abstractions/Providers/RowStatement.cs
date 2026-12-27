using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>A statement of a batch whose first row is read, held without boxing.</summary>
internal sealed class RowStatement<TRow> : BatchedStatement
{
    private readonly RowMaterializer<TRow> _materialize;
    private readonly bool _mayGiveNoRow;

    private bool _hasRow;

    public RowStatement(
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

    public TRow Row { get; private set; } = default!;

    public override bool ReadsRow => true;

    public override bool LacksRow => IsAnswered && !_hasRow && !_mayGiveNoRow;

    public override bool Read(IFieldReader reader)
    {
        Row = _materialize(reader);
        _hasRow = true;

        return true;
    }
}
