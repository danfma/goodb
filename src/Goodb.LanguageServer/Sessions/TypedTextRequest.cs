using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>
/// A request that is asked while one types: it takes the project of an older analysis, with the text as it is, and its
/// answer is not sent when the document is another by then.
/// </summary>
internal sealed class TypedTextRequest(
    RequestId id,
    IDocumentQuestion question,
    Document asked,
    Func<Document?> current,
    MessageWriter client
) : PendingRequest(id, question, asked, client)
{
    private readonly Document _asked = asked;

    protected override bool IsSuperseded => current() != _asked;

    public override void WaitFor(DiagnosisThread diagnosis, TypedTextThread typing)
    {
        if (diagnosis.Latest.Find(Uri) is null)
        {
            diagnosis.Ask(new AfterAnalysis(this, typing));
        }
        else
        {
            typing.Ask(this);
        }
    }

    protected override AnalyzedSource? Judged(AnalyzedSource source) =>
        IsSuperseded ? null : source with { Document = _asked };
}
