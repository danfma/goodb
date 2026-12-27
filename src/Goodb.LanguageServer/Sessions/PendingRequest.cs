using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>A request of the client that waits to be answered from an analysis of its document.</summary>
/// <param name="id">What the response repeats.</param>
/// <param name="question">What is asked.</param>
/// <param name="asked">The document as it was when it was asked about.</param>
/// <param name="current">The document as the client has it now, on any thread.</param>
/// <param name="client">Who is answered.</param>
internal abstract class PendingRequest(
    RequestId id,
    IDocumentQuestion question,
    Document asked,
    Func<Document?> current,
    MessageWriter client
) : ISnapshotQuestion
{
    public RequestId Id => id;

    public DocumentUri Uri => asked.Uri;

    // An edit is taken before it is diagnosed, and may come while the answer is made: it is asked before and after.
    private bool IsSuperseded => current() != asked;

    /// <summary>Has the request wait for the thread that answers it.</summary>
    public virtual void WaitFor(DiagnosisThread diagnosis, TypedTextThread typing) =>
        diagnosis.Ask(this);

    public void Answer(WorkspaceSnapshot snapshot)
    {
        var source = snapshot.Find(asked.Uri);

        if (source is null)
        {
            client.Respond(id, json => json.WriteNullValue());
        }
        else if (IsSuperseded || Judged(source) is not { } judged)
        {
            RefuseAsChanged();
        }
        else
        {
            Send(question.Answer(judged));
        }
    }

    public void Fail(Exception failure) =>
        client.Refuse(id, ErrorCode.InternalError, failure.Message);

    public void Cancel() =>
        client.Refuse(id, ErrorCode.RequestCancelled, "the request is cancelled");

    /// <summary>What the question is answered from: none when the analysis is of another document.</summary>
    protected abstract AnalyzedSource? Judged(AnalyzedSource source);

    private void Send(Action<Utf8JsonWriter> answer)
    {
        if (IsSuperseded)
        {
            RefuseAsChanged();
        }
        else
        {
            client.Respond(id, answer);
        }
    }

    // The client's document is another now, and it asks again about that one.
    private void RefuseAsChanged() =>
        client.Refuse(id, ErrorCode.ContentModified, "the document changed");

    /// <summary>The request that waits as its question does.</summary>
    /// <param name="id">What the response repeats.</param>
    /// <param name="question">What is asked.</param>
    /// <param name="asked">The document as it was when it was asked about.</param>
    /// <param name="current">The document as the client has it now, on any thread.</param>
    /// <param name="client">Who is answered.</param>
    public static PendingRequest Of(
        RequestId id,
        IDocumentQuestion question,
        Document asked,
        Func<Document?> current,
        MessageWriter client
    ) =>
        question is ITypedTextQuestion
            ? new TypedTextRequest(id, question, asked, current, client)
            : new SettledRequest(id, question, asked, current, client);
}
