using System;
using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence.Logging;

/// <summary>The one entry of a statement, written by whichever comes first: its end, its failure or its disposal.</summary>
internal sealed class StatementEntry
{
    private readonly SqlLog _log;
    private readonly PreparedStatement _statement;
    private readonly BoundParameters _parameters;
    private readonly long _started;

    private int _written;

    public StatementEntry(
        SqlLog log,
        AdmittedStatement statement,
        BoundParameters parameters,
        long started
    )
    {
        _log = log;
        _statement = statement.Prepared;
        _parameters = parameters;
        _started = started;

        // Without debug only a failure is written, which is rare: its parameters are read then, not at every statement.
        Statement =
            _statement.BindParameters is not null && log.Logger.IsEnabled(LogLevel.Debug)
                ? new AdmittedStatement(Noting(_statement), statement.TablesLeftToRole)
                : statement;
    }

    /// <summary>The statement to hand to the provider.</summary>
    public AdmittedStatement Statement { get; }

    public void Executed(int rows)
    {
        if (Claim() && _log.Logger.IsEnabled(LogLevel.Debug))
        {
            var elapsed = SqlLog.Elapsed(_started);
            // A batch is handed the statements as they are, so their parameters are read here.
            NoteNow();
            var parameters = _parameters.ToString();

            SqlLogMessages.StatementExecuted(
                _log.Logger,
                elapsed,
                rows,
                parameters,
                _statement.Sql
            );
        }
    }

    public void Stopped(int rows)
    {
        if (Claim() && _log.Logger.IsEnabled(LogLevel.Debug))
        {
            var elapsed = SqlLog.Elapsed(_started);
            NoteNow();
            var parameters = _parameters.ToString();

            SqlLogMessages.StatementStopped(_log.Logger, elapsed, rows, parameters, _statement.Sql);
        }
    }

    public void Failed(Exception exception, int rows, bool cancelledByCaller)
    {
        if (cancelledByCaller)
        {
            Cancelled(rows);

            return;
        }

        if (Claim() && _log.Logger.IsEnabled(LogLevel.Error))
        {
            var elapsed = SqlLog.Elapsed(_started);
            NoteNow();
            var parameters = _parameters.ToString();

            SqlLogMessages.StatementFailed(
                _log.Logger,
                exception,
                elapsed,
                rows,
                parameters,
                _statement.Sql
            );
        }
    }

    private void Cancelled(int rows)
    {
        if (Claim() && _log.Logger.IsEnabled(LogLevel.Debug))
        {
            var elapsed = SqlLog.Elapsed(_started);
            NoteNow();
            var parameters = _parameters.ToString();

            SqlLogMessages.StatementCancelled(
                _log.Logger,
                elapsed,
                rows,
                parameters,
                _statement.Sql
            );
        }
    }

    // Claimed also when the level is off, so that a level turned on meanwhile does not give a statement a second entry.
    private bool Claim() => Interlocked.Exchange(ref _written, 1) == 0;

    private PreparedStatement Noting(PreparedStatement statement) =>
        statement.BindingWith(writer =>
        {
            _parameters.Clear();
            statement.BindParameters!(new ParameterRecorder(writer, _parameters));
        });

    // Binds once more, to nothing, when the provider did not: without debug, or when the statement failed before it
    // was bound.
    private void NoteNow()
    {
        if (!_parameters.IsEmpty)
        {
            return;
        }

        try
        {
            _statement.BindParameters?.Invoke(new ParameterRecorder(provider: null, _parameters));
        }
        catch (Exception)
        {
            // The failure that is being logged is what the caller has to see, and it may be of this very binding.
        }
    }
}
