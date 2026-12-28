using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>A statement of a batch whose rows are all read into a list (080), held without boxing.</summary>
internal sealed class RowsStatement<TRow> : BatchedStatement
{
    private readonly RowMaterializer<TRow> _materialize;

    public RowsStatement(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        int capacity
    )
        : base(statement)
    {
        ArgumentNullException.ThrowIfNull(materialize);
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        _materialize = materialize;
        Rows = capacity > 0 ? new List<TRow>(capacity) : [];
    }

    public List<TRow> Rows { get; }

    public override bool ReadsRow => true;

    public override bool ReadsAllRows => true;

    public override bool Read(IFieldReader reader)
    {
        Rows.Add(_materialize(reader));

        return true;
    }
}
