using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>What the server takes of what the client offers in <c>initialize</c>.</summary>
/// <param name="Encoding">What characters are counted in.</param>
/// <param name="WatchesDisk">Whether the client tells of the files that the server asks for.</param>
/// <param name="TakesRelativePatterns">Whether it takes a pattern that is relative to a folder of the server's choice.</param>
/// <param name="OpenFolders">The folders that the client has open.</param>
/// <param name="ProcessId">The process of the client, which the server ends with.</param>
internal sealed record ClientAgreement(
    PositionEncoding Encoding,
    bool WatchesDisk,
    bool TakesRelativePatterns,
    WatchedArea OpenFolders,
    int? ProcessId
)
{
    /// <exception cref="MalformedMessageException">The parameters are not those of <c>initialize</c>.</exception>
    public static ClientAgreement With(JsonValue initialization) =>
        new(
            PositionEncoding.Negotiate(DocumentParameters.ReadEncodings(initialization)),
            WatchedFiles.AreOffered(initialization),
            WatchedFiles.TakesRelativePatterns(initialization),
            new WatchedArea(DocumentParameters.ReadOpenFolders(initialization)),
            DocumentParameters.ReadProcessId(initialization)
        );
}
