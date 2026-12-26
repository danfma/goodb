using Goodb.LanguageServer.Logging;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// Diagnoses on a thread of its own, so that the client is answered meanwhile. A newer state cancels the diagnosis that
/// runs, whose answer would be of no use; but not two in a row, or one who types faster than a diagnosis takes would
/// never be answered. The questions about a snapshot are answered on this thread too, once no state waits: what they
/// read is not of two threads, and they go as deep into a text as a diagnosis does.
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
    private readonly Action<WorkspaceSnapshot>? _analyzed;
    private readonly Thread _thread;
    private readonly object _gate = new();

    private readonly List<ISnapshotQuestion> _questions = [];

    private WorkspaceState? _next;
    private WorkspaceSnapshot _snapshot = WorkspaceSnapshot.Empty;
    private CancellationTokenSource? _running;
    private bool _wasCancelled;
    private bool _isStopped;

    private DiagnosisThread(
        WorkspaceDiagnosis diagnosis,
        IServerLog log,
        Action<WorkspaceSnapshot>? analyzed
    )
    {
        _diagnosis = diagnosis;
        _log = log;
        _analyzed = analyzed;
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

    /// <summary>Has a question answered from the analysis of what was taken before it.</summary>
    public void Ask(ISnapshotQuestion question)
    {
        lock (_gate)
        {
            _questions.Add(question);
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>Takes back the questions that are still waiting and that <paramref name="isWithdrawn"/>.</summary>
    public IReadOnlyList<ISnapshotQuestion> Withdraw(Predicate<ISnapshotQuestion> isWithdrawn)
    {
        lock (_gate)
        {
            var withdrawn = _questions.FindAll(isWithdrawn);
            _questions.RemoveAll(isWithdrawn);

            return withdrawn;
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
        while (WaitForNext() is { } next)
        {
            if (next.Question is { } question)
            {
                Answer(question);

                continue;
            }

            using var running = next.Running!;
            Diagnose(next.State!, running.Token);

            lock (_gate)
            {
                _running = null;
            }
        }
    }

    private void Answer(ISnapshotQuestion question)
    {
        try
        {
            question.Answer(_snapshot);
        }
        catch (Exception exception)
        {
            _log.Write($"A request failed: {exception}");
            question.Fail(exception);
        }
    }

    // An exception that leaves the thread ends the server.
    private void Diagnose(WorkspaceState state, CancellationToken cancellationToken)
    {
        try
        {
            _snapshot = _diagnosis.Run(state, cancellationToken);
            Remember(wasCancelled: false, state);
            Tell(_snapshot);
        }
        catch (OperationCanceledException)
        {
            Remember(wasCancelled: true, state);
        }
        catch (Exception exception)
        {
            _log.Write($"The diagnosis failed, and starts over: {exception}");
            _diagnosis.StartOver();
            _snapshot = WorkspaceSnapshot.Empty;
            Remember(wasCancelled: false, state);
        }
    }

    // One that fails to look at an analysis says nothing about the analysis, which stays.
    private void Tell(WorkspaceSnapshot snapshot)
    {
        try
        {
            _analyzed?.Invoke(snapshot);
        }
        catch (Exception exception)
        {
            _log.Write($"A request failed to follow an analysis: {exception}");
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

    // Null when the thread is to end. A state comes before the questions, which are about it.
    private Work? WaitForNext()
    {
        lock (_gate)
        {
            while (_next is null && _questions.Count == 0 && !_isStopped)
            {
                Monitor.Wait(_gate);
            }

            if (_isStopped)
            {
                return null;
            }

            if (_next is { } next)
            {
                _next = null;
                _running = new CancellationTokenSource();

                return new Work(next, _running, Question: null);
            }

            var question = _questions[0];
            _questions.RemoveAt(0);

            return new Work(State: null, Running: null, question);
        }
    }

    /// <param name="diagnosis">What diagnoses.</param>
    /// <param name="log">Where a failure is told.</param>
    /// <param name="analyzed">What looks at each analysis, on the thread.</param>
    public static DiagnosisThread Start(
        WorkspaceDiagnosis diagnosis,
        IServerLog log,
        Action<WorkspaceSnapshot>? analyzed = null
    )
    {
        var diagnosing = new DiagnosisThread(diagnosis, log, analyzed);
        diagnosing._thread.Start();

        return diagnosing;
    }

    // A state to diagnose, with what gives it up, or a question to answer.
    private sealed record Work(
        WorkspaceState? State,
        CancellationTokenSource? Running,
        ISnapshotQuestion? Question
    );
}
