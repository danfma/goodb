using System;
using System.Collections.Generic;
using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Core.Persistence.Logging;

/// <summary>
/// The rows of a query that is logged. Each enumeration sends the statement again, so each has an entry of its own. The
/// tokens reach the provider as the caller gave them.
/// </summary>
internal sealed class LoggedRows<TRow>(
    IDbSession session,
    SqlLog log,
    AdmittedStatement statement,
    RowMaterializer<TRow> materialize,
    CancellationToken callToken
) : IAsyncEnumerable<TRow>
{
    // When the query was made, which the first enumeration counts from; zero once it took it.
    private long _called = Stopwatch.GetTimestamp();

    public IAsyncEnumerator<TRow> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        var called = Interlocked.Exchange(ref _called, 0);
        var started = called == 0 ? Stopwatch.GetTimestamp() : called;
        var entry = log.Entry(statement, started);

        var rows = session
            .QueryAsync(entry.Statement, materialize, callToken)
            .GetAsyncEnumerator(cancellationToken);

        return new Enumerator(rows, entry, callToken, cancellationToken);
    }

    private sealed class Enumerator(
        IAsyncEnumerator<TRow> rows,
        StatementEntry entry,
        CancellationToken callToken,
        CancellationToken enumerationToken
    ) : IAsyncEnumerator<TRow>
    {
        private int _read;
        private bool _sent;
        private bool _isReading;

        private bool CancelledByCaller =>
            callToken.IsCancellationRequested || enumerationToken.IsCancellationRequested;

        public TRow Current => rows.Current;

        public async ValueTask<bool> MoveNextAsync()
        {
            _sent = true;
            var more = await ReadAsync().ConfigureAwait(false);

            if (more)
            {
                _read++;
            }
            else
            {
                entry.Executed(_read);
            }

            return more;
        }

        public async ValueTask DisposeAsync()
        {
            // Disposed while a row is read, which a provider may refuse: how the statement ended is for that read to say.
            var interruptsRead = _isReading;

            try
            {
                await rows.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (!interruptsRead)
            {
                Failed(exception);

                throw;
            }

            // One never asked for a row sent nothing.
            if (_sent)
            {
                entry.Stopped(_read);
            }
        }

        private async ValueTask<bool> ReadAsync()
        {
            _isReading = true;

            try
            {
                return await rows.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Failed(exception);

                throw;
            }
            finally
            {
                _isReading = false;
            }
        }

        private void Failed(Exception exception) =>
            entry.Failed(
                exception,
                _read,
                exception is OperationCanceledException && CancelledByCaller
            );
    }
}
