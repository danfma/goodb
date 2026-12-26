using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Sessions;

/// <summary>The conversation with one client, from <c>initialize</c> to <c>exit</c> or to the end of its stream.</summary>
/// <param name="messages">What the client says.</param>
/// <param name="client">Who is answered.</param>
/// <param name="log">Where a notification that is refused is told: nobody waits for an answer to it.</param>
/// <param name="synchronize">Makes the keeper of the documents, once it is agreed how the client tells of them.</param>
internal sealed class LanguageServerSession(
    MessageQueue messages,
    MessageWriter client,
    IServerLog log,
    Func<ClientAgreement, DocumentSynchronization> synchronize
)
{
    private const int Incremental = 2;

    private SessionStage _stage = SessionStage.Started;
    private ClientAgreement? _agreement;
    private DocumentSynchronization? _documents;

    /// <summary>Answers the client until it leaves.</summary>
    /// <returns>Whether it said that it would, with <c>shutdown</c>.</returns>
    public bool Run()
    {
        while (messages.Take() is { } body)
        {
            if (!Handle(body))
            {
                break;
            }

            // All that has come is taken before anything is diagnosed: an editor opens its documents one after the other.
            if (!messages.HasNext)
            {
                _documents?.Diagnose();
            }
        }

        return _stage == SessionStage.ShutDown;
    }

    // Whether the conversation goes on after the message.
    private bool Handle(ReadOnlySpan<byte> body)
    {
        try
        {
            var message = IncomingMessage.Parse(body);

            if (message.Method is not { } method)
            {
                TakeWithoutMethod(message);
            }
            else if (message.IsRequest)
            {
                Answer(message.Id, method, message.Parameters);
            }
            else if (method == "exit")
            {
                return false;
            }
            else if (_stage == SessionStage.Initialized)
            {
                Take(method, message.Parameters);
            }
        }
        catch (JsonException exception)
        {
            // If it was an edit, nothing says of which document, which keeps the text it had.
            client.Refuse(RequestId.Unknown, ErrorCode.ParseError, exception.Message);
        }

        return true;
    }

    private void TakeWithoutMethod(IncomingMessage message)
    {
        if (!message.IsResponse)
        {
            client.Refuse(message.Id, ErrorCode.InvalidRequest, "the message has no method");
        }
        else if (message.IsRefusal && message.Id.Is(WatchedFiles.RequestName))
        {
            log.Write(
                "The editor does not watch the files: they are read when one is opened or closed"
            );
            _documents?.LoseSightOfDisk();
        }
    }

    private void Answer(RequestId id, string method, JsonValue parameters)
    {
        switch (_stage, method)
        {
            case (SessionStage.Started, "initialize"):
                Initialize(id, parameters);

                break;
            case (SessionStage.Started, _):
                client.Refuse(id, ErrorCode.ServerNotInitialized, "initialize comes first");

                break;
            case (SessionStage.Initialized, "shutdown"):
                _stage = SessionStage.ShutDown;
                client.Respond(id, json => json.WriteNullValue());

                break;
            case (SessionStage.Initialized, not "initialize"):
                client.Refuse(id, ErrorCode.MethodNotFound, $"'{method}' is not supported");

                break;
            default:
                client.Refuse(id, ErrorCode.InvalidRequest, $"'{method}' comes too late");

                break;
        }
    }

    private void Initialize(RequestId id, JsonValue parameters)
    {
        try
        {
            _agreement = ClientAgreement.With(parameters);
            _documents = synchronize(_agreement);
            _stage = SessionStage.Initialized;
            client.Respond(id, json => WriteCapabilities(json, _agreement.Encoding));
        }
        catch (MalformedMessageException exception)
        {
            client.Refuse(id, ErrorCode.InvalidParams, exception.Message);
        }
    }

    private void Take(string method, JsonValue parameters)
    {
        try
        {
            if (method == "initialized" && _agreement is { WatchesDisk: true })
            {
                WatchedFiles.Ask(client);
            }

            _documents?.Take(method, parameters);
        }
        catch (MalformedMessageException exception)
        {
            log.Write($"'{method}' is refused: {exception.Message}");
        }
    }

    private static void WriteCapabilities(Utf8JsonWriter json, PositionEncoding encoding)
    {
        json.WriteStartObject();
        json.WriteStartObject("capabilities"u8);
        json.WriteString("positionEncoding"u8, encoding.Name);
        json.WriteStartObject("textDocumentSync"u8);
        json.WriteBoolean("openClose"u8, true);
        json.WriteNumber("change"u8, Incremental);
        json.WriteEndObject();
        json.WriteEndObject();
        json.WriteStartObject("serverInfo"u8);
        json.WriteString("name"u8, "goodb-language-server"u8);
        json.WriteString("version"u8, ServerVersion.Text);
        json.WriteEndObject();
        json.WriteEndObject();
    }
}
