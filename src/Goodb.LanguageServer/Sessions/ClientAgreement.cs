using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Sessions;

/// <summary>What the server takes of what the client offers in <c>initialize</c>.</summary>
/// <param name="Encoding">What characters are counted in.</param>
/// <param name="WatchesDisk">Whether the client tells of the files that the server asks for.</param>
/// <param name="RefreshesTokens">Whether the client asks for the tokens again when the server says so.</param>
internal sealed record ClientAgreement(
    PositionEncoding Encoding,
    bool WatchesDisk,
    bool RefreshesTokens
)
{
    /// <exception cref="MalformedMessageException">The parameters are not those of <c>initialize</c>.</exception>
    public static ClientAgreement With(JsonValue initialization) =>
        new(
            PositionEncoding.Negotiate(DocumentParameters.ReadEncodings(initialization)),
            WatchedFiles.AreOffered(initialization),
            initialization
                .Property("capabilities"u8)
                .Property("workspace"u8)
                .Property("semanticTokens"u8)
                .Property("refreshSupport"u8)
                .IsTrue
        );
}
