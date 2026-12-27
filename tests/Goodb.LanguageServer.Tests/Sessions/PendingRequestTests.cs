using System.Text;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Sessions;
using Goodb.LanguageServer.Tests.Requests;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Names;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// An edit is taken before it is diagnosed, when more messages are there: in between, the last analysis is of the text
// that was asked about, and the client has another one already.
public sealed class PendingRequestTests
{
    private static readonly Document _asked = Document.Open(
        DocumentUri.OfFile("/project/units.goql"),
        DocumentVersion.From(1),
        new DocumentText("asked")
    );

    [Test]
    public async Task A_request_is_refused_when_its_document_was_edited_and_not_diagnosed_yet()
    {
        var edited = Document.Open(_asked.Uri, DocumentVersion.From(2), new DocumentText("edited"));

        var answer = AnswerWhen(() => edited);

        await Assert.That(answer).Contains("\"code\":-32801");
    }

    // The edit comes while the answer is made.
    [Test]
    public async Task An_answer_is_not_sent_once_its_document_is_edited()
    {
        var edited = Document.Open(_asked.Uri, DocumentVersion.From(2), new DocumentText("edited"));
        var versions = new Queue<Document>([_asked, edited]);

        var answer = AnswerWhen(() => versions.Count > 1 ? versions.Dequeue() : versions.Peek());

        await Assert.That(answer).Contains("\"code\":-32801");
    }

    [Test]
    public async Task A_request_is_answered_while_its_document_is_the_one_that_was_asked_about()
    {
        var answer = AnswerWhen(() => _asked);

        await Assert.That(answer).Contains("\"result\":\"asked\"");
    }

    // What the client is told from an analysis of the document that was asked about, with the document it has by then.
    private static string AnswerWhen(Func<Document?> current)
    {
        using var output = new MemoryStream();
        using var client = new MessageWriter(output);
        using var text = new TextRequest();

        var analyzed = new AnalyzedSource(
            _asked,
            _asked.Uri.Path,
            Project: null,
            new NameIndex(),
            new Dictionary<string, Document>(),
            Settings: default
        );

        var request = PendingRequest.Of(
            RequestId.Unknown,
            text.Read(_asked.Uri, default, PositionEncoding.Utf16),
            _asked,
            current,
            client
        );

        request.Answer(
            new WorkspaceSnapshot(
                [],
                new Dictionary<DocumentUri, AnalyzedSource> { [_asked.Uri] = analyzed }
            )
        );

        return Encoding.UTF8.GetString(output.ToArray());
    }
}
