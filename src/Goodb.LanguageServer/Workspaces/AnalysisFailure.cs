using Goodb.LanguageServer.Documents;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// The diagnostic of a file that the front end failed over, which is not one of GoodbQL: without it the file would seem to
/// have no problem.
/// </summary>
internal static class AnalysisFailure
{
    private static readonly DiagnosticDescriptor Descriptor = new(
        id: "analysis-failed",
        title: "GoodbQL was not analyzed",
        messageFormat: "GoodbQL could not analyze this document: {0}",
        category: "GoodbQL",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static DiagnosticInfo Of(string path, Exception exception) =>
        new(
            Descriptor,
            new LocationInfo(path, default, default),
            new EquatableArray<string>([exception.Message])
        );

    /// <summary>The same failure in each file, when it is of them together and no one of them is to blame.</summary>
    public static IReadOnlyList<DiagnosticInfo> InEach(
        IEnumerable<Document> documents,
        DiagnosticInfo failure
    ) =>
        [
            .. documents.Select(x =>
                failure with
                {
                    Location = new LocationInfo(x.Uri.Path, default, default),
                }
            ),
        ];
}
