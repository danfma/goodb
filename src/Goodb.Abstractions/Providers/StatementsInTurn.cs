using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>The statements of a batch (053) one after the other, as a provider without batches runs them.</summary>
/// <remarks>
/// Each is checked when its turn comes. A provider that refuses a statement for what the database holds, as one whose
/// <see cref="IDbSession.HoldsPolicies"/> is true, first looks at the
/// <see cref="AdmittedStatement.TablesLeftToRole"/> of every statement, and at whether any
/// <see cref="AdmittedStatement.DependsOnSessionValues"/>, so that none is run when one is refused.
/// </remarks>
public static class StatementsInTurn
{
    /// <summary>
    /// Runs each statement through <paramref name="session"/> and answers it, and stops at one that lacks its row.
    /// </summary>
    /// <param name="session">The session that runs each.</param>
    /// <param name="statements">The statements.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the statements that ran are answered.</returns>
    public static async ValueTask ExecuteAsync(
        IDbSession session,
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(statements);

        foreach (var batched in statements)
        {
            if (!batched.ReadsRow)
            {
                var affected = await session
                    .ExecuteAsync(batched.Statement, cancellationToken)
                    .ConfigureAwait(false);

                batched.Answer(affected);

                continue;
            }

            var rows = batched.ReadsAllRows
                ? await ReadAllRowsAsync(session, batched, cancellationToken).ConfigureAwait(false)
                : await ReadFirstRowAsync(session, batched, cancellationToken)
                    .ConfigureAwait(false);

            batched.Answer(rows);

            if (batched.LacksRow)
            {
                return;
            }
        }
    }

    // How many rows were taken: the first, when there is one.
    private static async ValueTask<int> ReadFirstRowAsync(
        IDbSession session,
        BatchedStatement batched,
        CancellationToken cancellationToken
    )
    {
        await foreach (
            var _ in session
                .QueryAsync<bool>(batched.Statement, batched.Read, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return 1;
        }

        return 0;
    }

    // Every row of the statement, in the order the database gives them.
    private static async ValueTask<int> ReadAllRowsAsync(
        IDbSession session,
        BatchedStatement batched,
        CancellationToken cancellationToken
    )
    {
        var count = 0;

        await foreach (
            var _ in session
                .QueryAsync<bool>(batched.Statement, batched.Read, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            count++;
        }

        return count;
    }
}
