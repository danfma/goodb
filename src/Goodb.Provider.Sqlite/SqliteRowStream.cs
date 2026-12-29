using System.Collections.Generic;
using System.Threading;
using Goodb.Abstractions.Querying;
using Goodb.Provider.Sqlite.Io;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Streams rows of a SQLite query one step at a time, taking <see cref="GuardedConnection"/>'s lock only around each
/// step and final cleanup so a paused caller blocks nothing and a concurrent close never races on the driver's
/// reader, command list, or native statement handle.
/// </summary>
internal sealed class SqliteRowStream<TRow>(
    SqliteSession session,
    PreparedStatement statement,
    RowMaterializer<TRow> materialize,
    CancellationToken defaultToken
) : IAsyncEnumerable<TRow>
{
    public IAsyncEnumerator<TRow> GetAsyncEnumerator(
        CancellationToken cancellationToken = default
    ) => new Enumerator(session, statement, materialize, defaultToken, cancellationToken);

    private sealed class Enumerator : IAsyncEnumerator<TRow>
    {
        private readonly SqliteSession _session;
        private readonly PreparedStatement _statement;
        private readonly RowMaterializer<TRow> _materialize;
        private readonly CancellationTokenSource? _linked;
        private readonly CancellationToken _cancellationToken;

        private SqliteCommand? _command;
        private SqliteDataReader? _reader;
        private SqliteFieldReader? _fieldReader;
        private TRow _current = default!;
        private bool _started;
        private bool _ended;

        public Enumerator(
            SqliteSession session,
            PreparedStatement statement,
            RowMaterializer<TRow> materialize,
            CancellationToken defaultToken,
            CancellationToken enumeratorToken
        )
        {
            _session = session;
            _statement = statement;
            _materialize = materialize;

            (_linked, _cancellationToken) = Combine(defaultToken, enumeratorToken);
        }

        public TRow Current => _current;

        public ValueTask<bool> MoveNextAsync()
        {
            if (_ended)
            {
                return ValueTask.FromResult(false);
            }

            try
            {
                if (!_started)
                {
                    _started = true;
                    (_command, _reader) = _session.StartStreaming(_statement, _cancellationToken);
                    _fieldReader = new SqliteFieldReader(_reader);
                }

                if (
                    _session.ReadNext(
                        _reader!,
                        _fieldReader!,
                        _materialize,
                        out _current,
                        _cancellationToken
                    )
                )
                {
                    return ValueTask.FromResult(true);
                }

                Finish();

                return ValueTask.FromResult(false);
            }
            catch (OperationCanceledException exception)
                when (exception.CancellationToken == _cancellationToken)
            {
                Finish();

                return ValueTask.FromCanceled<bool>(_cancellationToken);
            }
            catch (Exception exception)
            {
                Finish();

                return ValueTask.FromException<bool>(exception);
            }
        }

        public ValueTask DisposeAsync()
        {
            Finish();

            return ValueTask.CompletedTask;
        }

        private void Finish()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;

            var command = _command;
            var reader = _reader;

            _command = null;
            _reader = null;
            _fieldReader = null;

            try
            {
                if (command is not null && reader is not null)
                {
                    _session.FinishStreaming(reader, command);
                }
            }
            finally
            {
                _linked?.Dispose();
            }
        }

        private static (CancellationTokenSource? Linked, CancellationToken Token) Combine(
            CancellationToken first,
            CancellationToken second
        )
        {
            if (!first.CanBeCanceled)
            {
                return (null, second);
            }

            if (!second.CanBeCanceled || first == second)
            {
                return (null, first);
            }

            var linked = CancellationTokenSource.CreateLinkedTokenSource(first, second);

            return (linked, linked.Token);
        }
    }
}
