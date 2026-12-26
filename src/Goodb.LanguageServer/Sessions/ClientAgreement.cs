using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Sessions;

/// <summary>What the server takes of what the client offers in <c>initialize</c>.</summary>
/// <param name="Encoding">What characters are counted in.</param>
/// <param name="WatchesDisk">Whether the client tells of the files that the server asks for.</param>
internal sealed record ClientAgreement(PositionEncoding Encoding, bool WatchesDisk)
{
    /// <exception cref="MalformedMessageException">The parameters are not those of <c>initialize</c>.</exception>
    public static ClientAgreement With(JsonValue initialization) =>
        new(
            PositionEncoding.Negotiate(DocumentParameters.ReadEncodings(initialization)),
            WatchedFiles.AreOffered(initialization)
        );
}
