using Goodb.LanguageServer.Logging;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// The questions that wait for a thread, in the order asked. It is of no thread by itself: who has it holds a lock
/// around each use.
/// </summary>
internal sealed class PendingQuestions
{
    private readonly List<ISnapshotQuestion> _waiting = [];

    public bool IsEmpty => _waiting.Count == 0;

    public void Add(ISnapshotQuestion question) => _waiting.Add(question);

    public IReadOnlyList<ISnapshotQuestion> Withdraw(Predicate<ISnapshotQuestion> isWithdrawn)
    {
        var withdrawn = _waiting.FindAll(isWithdrawn);
        _waiting.RemoveAll(isWithdrawn);

        return withdrawn;
    }

    public ISnapshotQuestion TakeFirst()
    {
        var question = _waiting[0];
        _waiting.RemoveAt(0);

        return question;
    }

    // An exception that leaves the thread ends the server.
    public static void Answer(
        ISnapshotQuestion question,
        WorkspaceSnapshot snapshot,
        IServerLog log
    )
    {
        try
        {
            question.Answer(snapshot);
        }
        catch (Exception exception)
        {
            log.Write($"A request failed: {exception}");
            question.Fail(exception);
        }
    }
}
