using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;

namespace Goodb.LanguageServer.Sessions;

/// <summary>The conversation with one client, from <c>initialize</c> to <c>exit</c> or to the end of its stream.</summary>
/// <param name="messages">What the client says.</param>
/// <param name="client">Who is answered.</param>
/// <param name="log">Where a notification that is refused is told: nobody waits for an answer to it.</param>
/// <param name="synchronize">Makes the keeper of the documents, once it is agreed how the client tells of them.</param>
/// <param name="requests">The requests about documents that are taken, each of a method of its own.</param>
internal sealed class LanguageServerSession(
    MessageQueue messages,
    MessageWriter client,
    IServerLog log,
    Func<ClientAgreement, DocumentSynchronization> synchronize,
    IReadOnlyList<ILanguageRequest> requests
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
        else if (message.IsRefusal && message.Id.StartsAs(WatchedFiles.RequestName))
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
                Cancel(_ => true);
                _stage = SessionStage.ShutDown;
                client.Respond(id, json => json.WriteNullValue());

                break;
            case (SessionStage.Initialized, not "initialize"):
                Ask(id, method, parameters);

                break;
            default:
                client.Refuse(id, ErrorCode.InvalidRequest, $"'{method}' comes too late");

                break;
        }
    }

    private void Ask(RequestId id, string method, JsonValue parameters)
    {
        if (requests.FirstOrDefault(x => x.Method == method) is not { } request)
        {
            client.Refuse(id, ErrorCode.MethodNotFound, $"'{method}' is not supported");

            return;
        }

        try
        {
            var question = request.Read(
                DocumentParameters.ReadIdentifier(parameters),
                parameters,
                _agreement!.Encoding
            );

            if (_documents!.Find(question.Document) is { } document)
            {
                var documents = _documents;

                documents.Ask(
                    PendingRequest.Of(
                        id,
                        question,
                        document,
                        () => documents.Find(question.Document),
                        client
                    )
                );
            }
            else
            {
                client.Respond(id, json => json.WriteNullValue());
            }
        }
        catch (MalformedMessageException exception)
        {
            client.Refuse(id, ErrorCode.InvalidParams, exception.Message);
        }
    }

    private void Cancel(Func<PendingRequest, bool> isCancelled)
    {
        foreach (var request in _documents?.Withdraw(isCancelled) ?? [])
        {
            request.Cancel();
        }
    }

    private void Initialize(RequestId id, JsonValue parameters)
    {
        try
        {
            _agreement = ClientAgreement.With(parameters);

            foreach (var request in requests)
            {
                request.Agree(parameters);
            }

            _documents = synchronize(_agreement);
            _stage = SessionStage.Initialized;

            if (_agreement.ProcessId is { } process)
            {
                ClientProcess.WhenEnded(process, messages.End);
            }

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

            if (method == "$/cancelRequest")
            {
                var cancelled = RequestId.From(parameters.Property("id"u8));
                Cancel(x => x.Id == cancelled);

                return;
            }

            _documents?.Take(method, parameters);
        }
        catch (MalformedMessageException exception)
        {
            log.Write($"'{method}' is refused: {exception.Message}");
        }
    }

    private void WriteCapabilities(Utf8JsonWriter json, PositionEncoding encoding)
    {
        json.WriteStartObject();
        json.WriteStartObject("capabilities"u8);
        json.WriteString("positionEncoding"u8, encoding.Name);
        json.WriteStartObject("textDocumentSync"u8);
        json.WriteBoolean("openClose"u8, true);
        json.WriteNumber("change"u8, Incremental);
        json.WriteEndObject();

        foreach (var request in requests)
        {
            request.Announce(json);
        }

        json.WriteEndObject();
        json.WriteStartObject("serverInfo"u8);
        json.WriteString("name"u8, "goodb-language-server"u8);
        json.WriteString("version"u8, ServerVersion.Text);
        json.WriteEndObject();
        json.WriteEndObject();
    }
}
