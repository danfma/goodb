using Goodb.LanguageServer.Logging;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// Diagnoses on a thread of its own, so that the client is answered meanwhile. A newer state cancels the diagnosis that
/// runs, whose answer would be of no use; but not two in a row, or one who types faster than a diagnosis takes would
/// never be answered.
/// </summary>
internal sealed class DiagnosisThread : IDisposable
{
    // The parsers and the rules go down with the nesting of a text. A thread has much less than the 8 MB of the main one
    // by default, and memory is only taken as far down as it is used.
    private const int StackSize = 16 * 1024 * 1024;

    // A read that does not return, as of a pipe in place of a file, must not keep the server from ending.
    private static readonly TimeSpan PatienceToStop = TimeSpan.FromSeconds(1);

    private readonly WorkspaceDiagnosis _diagnosis;
    private readonly IServerLog _log;
    private readonly Thread _thread;
    private readonly object _gate = new();

    private WorkspaceState? _next;
    private CancellationTokenSource? _running;
    private bool _wasCancelled;
    private bool _isStopped;

    private DiagnosisThread(WorkspaceDiagnosis diagnosis, IServerLog log)
    {
        _diagnosis = diagnosis;
        _log = log;
        _thread = new Thread(Run, StackSize) { IsBackground = true, Name = "Diagnosis" };
    }

    /// <summary>Has a state diagnosed, instead of the one that still waits.</summary>
    public void Take(WorkspaceState state)
    {
        lock (_gate)
        {
            _next = _next is null ? state : state.InPlaceOf(_next);

            if (!_wasCancelled)
            {
                _running?.Cancel();
            }

            Monitor.Pulse(_gate);
        }
    }

    /// <summary>Ends the thread; nothing is told after this returns, unless the diagnosis does not end.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _isStopped = true;
            _running?.Cancel();
            Monitor.Pulse(_gate);
        }

        _thread.Join(PatienceToStop);
    }

    private void Run()
    {
        while (WaitForNext() is var (state, running))
        {
            using (running)
            {
                Diagnose(state, running.Token);

                lock (_gate)
                {
                    _running = null;
                }
            }
        }
    }

    // An exception that leaves the thread ends the server.
    private void Diagnose(WorkspaceState state, CancellationToken cancellationToken)
    {
        try
        {
            _diagnosis.Run(state, cancellationToken);
            Remember(wasCancelled: false, state);
        }
        catch (OperationCanceledException)
        {
            Remember(wasCancelled: true, state);
        }
        catch (Exception exception)
        {
            _log.Write($"The diagnosis failed, and starts over: {exception}");
            _diagnosis.StartOver();
            Remember(wasCancelled: false, state);
        }
    }

    // What a state that was given up says has happened, the next one has to say too.
    private void Remember(bool wasCancelled, WorkspaceState state)
    {
        lock (_gate)
        {
            _wasCancelled = wasCancelled;

            if (wasCancelled && _next is not null)
            {
                _next = _next.InPlaceOf(state);
            }
        }
    }

    // Null when the thread is to end.
    private (WorkspaceState State, CancellationTokenSource Running)? WaitForNext()
    {
        lock (_gate)
        {
            while (_next is null && !_isStopped)
            {
                Monitor.Wait(_gate);
            }

            if (_isStopped)
            {
                return null;
            }

            var next = _next!;
            _next = null;
            _running = new CancellationTokenSource();

            return (next, _running);
        }
    }

    public static DiagnosisThread Start(WorkspaceDiagnosis diagnosis, IServerLog log)
    {
        var diagnosing = new DiagnosisThread(diagnosis, log);
        diagnosing._thread.Start();

        return diagnosing;
    }
}
