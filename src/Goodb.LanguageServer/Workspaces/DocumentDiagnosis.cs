using Goodb.LanguageServer.Documents;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What is wrong with one file.</summary>
internal sealed record DocumentDiagnosis(Document Document, EquatableArray<DiagnosticInfo> Problems)
{
    /// <summary>What the projects that hold one file say of it, each problem once.</summary>
    public static DocumentDiagnosis Union(IEnumerable<DocumentDiagnosis> ofOneFile)
    {
        var all = ofOneFile.ToList();

        return all.Count == 1
            ? all[0]
            : all[0] with
            {
                Problems = new EquatableArray<DiagnosticInfo>([
                    .. all.SelectMany(x => x.Problems).Distinct(),
                ]),
            };
    }
}
