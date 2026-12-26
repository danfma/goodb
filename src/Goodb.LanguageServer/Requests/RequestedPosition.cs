using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Requests;

/// <summary>A place as the client writes it, in the parameters of what it sends.</summary>
internal static class RequestedPosition
{
    /// <exception cref="MalformedMessageException">It is not a place.</exception>
    public static TextPosition Read(JsonValue position)
    {
        var line = position.Property("line"u8).Integer();
        var character = position.Property("character"u8).Integer();

        return line >= 0 && character >= 0
            ? TextPosition.From(line, character)
            : throw new MalformedMessageException("a position is before the text");
    }
}
