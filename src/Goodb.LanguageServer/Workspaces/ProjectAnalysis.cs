namespace Goodb.LanguageServer.Workspaces;

/// <summary>What one analysis of a project found.</summary>
/// <param name="Diagnoses">What is wrong with each of its files.</param>
/// <param name="Sources">Its files with entities and units, as they were read.</param>
internal sealed record ProjectAnalysis(
    IReadOnlyList<DocumentDiagnosis> Diagnoses,
    IReadOnlyList<AnalyzedSource> Sources
)
{
    public static ProjectAnalysis Empty { get; } = new([], []);
}
