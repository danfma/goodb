using System.Collections.Generic;

namespace Goodb.Core.Persistence;

/// <summary>
/// The rows of a query the caller has not enumerated yet. The transaction they are read in is the one active
/// when the enumeration starts, which may not be the one active when the query was created.
/// </summary>
internal sealed class SessionRows<TRow>(Session session, IAsyncEnumerable<TRow> rows)
    : IAsyncEnumerable<TRow>
{
    public IAsyncEnumerator<TRow> GetAsyncEnumerator(
        CancellationToken cancellationToken = default
    ) => session.ObserveAsync(rows).GetAsyncEnumerator(cancellationToken);
}
