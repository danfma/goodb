namespace Goodb.Abstractions.Querying;

/// <summary>A statement of a batch of which only the changed rows are counted.</summary>
public sealed class BatchedCount : BatchedStatement
{
    internal BatchedCount(PreparedStatement statement)
        : base(statement) { }

    /// <inheritdoc/>
    public override bool ReadsRow => false;
}
