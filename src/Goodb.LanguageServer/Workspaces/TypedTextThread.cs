using Goodb.LanguageServer.Logging;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// Answers, on a thread of its own and from the last analysis that there is, what is asked while one types: an answer
/// does not wait for the diagnosis that runs meanwhile.
/// </summary>
internal sealed class TypedTextThread : IDisposable
{
    // As deep as the diagnosis, which reads the same texts.
    private const int StackSize = 16 * 1024 * 1024;

    private static readonly TimeSpan PatienceToStop = TimeSpan.FromSeconds(1);

    private readonly Func<WorkspaceSnapshot> _latest;
    private readonly IServerLog _log;
    private readonly Thread _thread;
    private readonly object _gate = new();
    private readonly PendingQuestions _questions = new();

    private bool _isStopped;

    private TypedTextThread(Func<WorkspaceSnapshot> latest, IServerLog log)
    {
        _latest = latest;
        _log = log;
        _thread = new Thread(Run, StackSize) { IsBackground = true, Name = "Typed text" };
    }

    /// <summary>Has a question answered.</summary>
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
            return _questions.Withdraw(isWithdrawn);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _isStopped = true;
            Monitor.Pulse(_gate);
        }

        _thread.Join(PatienceToStop);
    }

    private void Run()
    {
        while (WaitForNext() is { } question)
        {
            PendingQuestions.Answer(question, _latest(), _log);
        }
    }

    // Null when the thread is to end.
    private ISnapshotQuestion? WaitForNext()
    {
        lock (_gate)
        {
            while (_questions.IsEmpty && !_isStopped)
            {
                Monitor.Wait(_gate);
            }

            if (_isStopped)
            {
                return null;
            }

            return _questions.TakeFirst();
        }
    }

    public static TypedTextThread Start(Func<WorkspaceSnapshot> latest, IServerLog log)
    {
        var answering = new TypedTextThread(latest, log);
        answering._thread.Start();

        return answering;
    }
}
