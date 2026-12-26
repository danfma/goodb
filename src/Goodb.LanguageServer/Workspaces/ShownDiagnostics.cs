using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What the audience was told of each file, so that it is told only of what is another now.</summary>
internal sealed class ShownDiagnostics(IDiagnosticAudience audience)
{
    private readonly Dictionary<DocumentUri, DocumentDiagnosis> _shown = [];

    /// <summary>Shows what was found; a file that is not in it any more is left without diagnostics.</summary>
    public void Show(IReadOnlyList<DocumentDiagnosis> found)
    {
        foreach (var uri in _shown.Keys.Except(found.Select(x => x.Document.Uri)).ToList())
        {
            _shown.Remove(uri, out var gone);
            audience.Clear(gone!.Document.Uri);
        }

        foreach (var diagnosis in found)
        {
            Show(diagnosis);
        }
    }

    // Each version of an open document is answered, even with what the last one was. Of another file only a change is
    // told, and the client has none to begin with.
    private void Show(DocumentDiagnosis diagnosis)
    {
        var document = diagnosis.Document;
        var known = _shown.GetValueOrDefault(document.Uri);

        if (known is null ? IsNothing(diagnosis) : IsTold(known, diagnosis))
        {
            return;
        }

        // A client may take two spellings of a URI for two files.
        if (known is not null && known.Document.Uri.Value != document.Uri.Value)
        {
            audience.Clear(known.Document.Uri);
        }

        audience.Show(diagnosis);

        if (IsNothing(diagnosis))
        {
            _shown.Remove(document.Uri);
        }
        else
        {
            _shown[document.Uri] = diagnosis;
        }
    }

    private static bool IsNothing(DocumentDiagnosis diagnosis) =>
        !diagnosis.Document.IsOpen && diagnosis.Problems.Count == 0;

    private static bool IsTold(DocumentDiagnosis known, DocumentDiagnosis found) =>
        known.Problems == found.Problems
        && (
            known.Document == found.Document
            || (!found.Document.IsOpen && HaveOnePlace(known, found))
        );

    // The columns that the client counts follow from the text too.
    private static bool HaveOnePlace(DocumentDiagnosis known, DocumentDiagnosis found) =>
        found.Problems.Count == 0 || known.Document.Text.Content == found.Document.Text.Content;
}
