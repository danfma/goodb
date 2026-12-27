using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>A request that is answered from the analysis of the document that it was asked about.</summary>
internal sealed class SettledRequest(
    RequestId id,
    IDocumentQuestion question,
    Document asked,
    Func<Document?> current,
    MessageWriter client
) : PendingRequest(id, question, asked, current, client)
{
    private readonly Document _asked = asked;

    protected override AnalyzedSource? Judged(AnalyzedSource source) =>
        source.Document == _asked ? source : null;
}
