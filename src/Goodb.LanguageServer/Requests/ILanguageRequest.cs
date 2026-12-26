using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Requests;

/// <summary>A request of the protocol about a document, which says that the server takes it and answers it.</summary>
internal interface ILanguageRequest
{
    string Method { get; }

    /// <summary>Writes the properties of <c>capabilities</c> that say it is taken.</summary>
    void Announce(Utf8JsonWriter capabilities);

    /// <summary>Takes what the client offers for this request, before any is read.</summary>
    /// <param name="initialization">The parameters of <c>initialize</c>.</param>
    void Agree(JsonValue initialization) { }

    /// <summary>Reads what one request asks of its document, on the thread of the session.</summary>
    /// <param name="document">The document it is about.</param>
    /// <param name="parameters">All its parameters.</param>
    /// <param name="encoding">What characters are counted in.</param>
    /// <exception cref="MalformedMessageException">The parameters lack something.</exception>
    IDocumentQuestion Read(DocumentUri document, JsonValue parameters, PositionEncoding encoding);
}
