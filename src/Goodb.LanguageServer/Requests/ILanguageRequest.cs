using System.Text.Json;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Sessions;

namespace Goodb.LanguageServer.Requests;

/// <summary>A request of the protocol about a document, which says that the server takes it and answers it.</summary>
internal interface ILanguageRequest
{
    string Method { get; }

    /// <summary>Writes the properties of <c>capabilities</c> that say it is taken.</summary>
    void Announce(Utf8JsonWriter capabilities);

    /// <summary>Reads what one request asks, on the thread of the session.</summary>
    /// <exception cref="MalformedMessageException">The parameters lack something.</exception>
    IDocumentQuestion Read(JsonValue parameters, ClientAgreement agreement);
}
