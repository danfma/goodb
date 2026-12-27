using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Goodb.Core.Persistence;

/// <summary>
/// The rows of a query the caller has not enumerated yet. The transaction they are read in is the one active
/// when the enumeration starts, which may not be the one active when the query was created.
/// </summary>
internal sealed class SessionRows<TRow>(
    Session session,
    IAsyncEnumerable<TRow> rows,
    bool locksRows
) : IAsyncEnumerable<TRow>
{
    public IAsyncEnumerator<TRow> GetAsyncEnumerator(
        CancellationToken cancellationToken = default
    ) =>
        locksRows
            ? LockedAsync(cancellationToken).GetAsyncEnumerator(cancellationToken)
            : session.ObserveAsync(rows).GetAsyncEnumerator(cancellationToken);

    // The statement is sent at the first row that is asked for, which may be after the transaction ended (059).
    private async IAsyncEnumerable<TRow> LockedAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        session.RequireTransaction();

        await foreach (
            var row in session
                .ObserveAsync(rows)
                .WithCancellation(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            yield return row;
        }
    }
}
