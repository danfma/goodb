using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Goodb.Abstractions.Providers;

namespace Goodb.Core.Persistence.Logging;

/// <summary>
/// The entries of the statements of one batch (053), one for each. They travel together, so the time of each is that
/// of the batch.
/// </summary>
internal sealed class LoggedBatch
{
    private readonly IReadOnlyList<(BatchedStatement Batched, StatementEntry Entry)> _entries;

    public LoggedBatch(SqlLog log, IReadOnlyList<BatchedStatement> statements)
    {
        var started = Stopwatch.GetTimestamp();
        _entries = [.. statements.Select(x => (x, log.Entry(x.Statement, started)))];
    }

    public void Executed()
    {
        foreach (var (batched, entry) in _entries)
        {
            Answered(batched, entry);
        }
    }

    /// <summary>
    /// Those that were answered ran; the first that was not is the one that failed, and those after it have no entry:
    /// the server ran none of them after a failure of its own, and may have run them after one of C#. A commit that the
    /// database refuses after it answered them all is the failure of the last.
    /// </summary>
    public void Failed(Exception exception, bool cancelledByCaller)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            var (batched, entry) = _entries[i];

            if (batched.IsAnswered && i < _entries.Count - 1)
            {
                Answered(batched, entry);

                continue;
            }

            entry.Failed(exception, batched.RowsAffected, cancelledByCaller);

            return;
        }
    }

    // As a statement of its own does: the one whose first row is taken stops there.
    private static void Answered(BatchedStatement batched, StatementEntry entry)
    {
        if (batched.ReadsRow && !batched.ReadsAllRows && batched.RowsAffected > 0)
        {
            entry.Stopped(batched.RowsAffected);

            return;
        }

        entry.Executed(batched.RowsAffected);
    }
}
