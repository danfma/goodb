using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Querying;

/// <summary>The hold of one call on a batch, which ends with the call unless it sent the batch.</summary>
internal readonly struct BatchClaim(StatementBatch batch) : IDisposable
{
    // The statements, to hand to the provider: from here on the batch counts as sent, whatever comes of it.
    public IReadOnlyList<BatchedStatement> Send()
    {
        batch.MarkSent();

        return batch.Statements;
    }

    public void Dispose() => batch.Release();
}
