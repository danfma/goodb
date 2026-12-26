using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What one analysis of the workspace found, which every feature reads. It does not change.</summary>
/// <param name="Diagnoses">What is wrong with each file of the projects and of the open documents.</param>
/// <param name="Sources">Each open document with entities and units, as the project that is its own read it.</param>
internal sealed record WorkspaceSnapshot(
    IReadOnlyList<DocumentDiagnosis> Diagnoses,
    IReadOnlyDictionary<DocumentUri, AnalyzedSource> Sources
)
{
    public static WorkspaceSnapshot Empty { get; } =
        new([], new Dictionary<DocumentUri, AnalyzedSource>());

    public AnalyzedSource? Find(DocumentUri uri) => Sources.GetValueOrDefault(uri);
}
