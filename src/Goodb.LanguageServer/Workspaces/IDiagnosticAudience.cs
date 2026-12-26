using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>Who is told of what is wrong with each file.</summary>
internal interface IDiagnosticAudience
{
    /// <summary>Shows the diagnostics of one state of a file, in place of those it has.</summary>
    void Show(DocumentDiagnosis diagnosis);

    /// <summary>Leaves a file that is not judged any more without diagnostics.</summary>
    void Clear(DocumentUri uri);
}
