using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>A request of the client that waits for the analysis of its document.</summary>
/// <param name="id">What the response repeats.</param>
/// <param name="question">What is asked.</param>
/// <param name="asked">The document as it was when it was asked about.</param>
/// <param name="client">Who is answered.</param>
internal sealed class PendingRequest(
    RequestId id,
    IDocumentQuestion question,
    Document asked,
    MessageWriter client
) : ISnapshotQuestion
{
    public RequestId Id => id;

    public void Answer(WorkspaceSnapshot snapshot)
    {
        var source = snapshot.Find(asked.Uri);

        if (source is null)
        {
            client.Respond(id, json => json.WriteNullValue());
        }
        else if (source.Document != asked)
        {
            // The client's document is another now, and it asks again about that one.
            client.Refuse(id, ErrorCode.ContentModified, "the document changed");
        }
        else
        {
            client.Respond(id, question.Answer(source));
        }
    }

    public void Fail(Exception failure) =>
        client.Refuse(id, ErrorCode.InternalError, failure.Message);

    public void Cancel() =>
        client.Refuse(id, ErrorCode.RequestCancelled, "the request is cancelled");
}
