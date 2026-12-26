using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Sessions;

/// <summary>
/// The log of the editor, with <c>window/logMessage</c>. The standard error is a pipe that a client may never read, and
/// a server that writes to a full one stops for good.
/// </summary>
internal sealed class ClientLog(MessageWriter client) : IServerLog
{
    private const int Warning = 2;

    public void Write(string message) =>
        client.Notify(
            "window/logMessage",
            json =>
            {
                json.WriteStartObject();
                json.WriteNumber("type"u8, Warning);
                json.WriteString("message"u8, message);
                json.WriteEndObject();
            }
        );
}
