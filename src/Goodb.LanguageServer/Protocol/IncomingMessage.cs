using System.Text.Json;

namespace Goodb.LanguageServer.Protocol;

/// <summary>A message of the client: a request, a notification, or its response to a request.</summary>
internal readonly ref struct IncomingMessage
{
    private readonly JsonValue _whole;

    private IncomingMessage(JsonValue whole) => _whole = whole;

    /// <summary>What is asked or told; <see langword="null"/> when the message does not say.</summary>
    public string? Method =>
        _whole.Property("method"u8) is { IsText: true } method ? method.Text() : null;

    public JsonValue Parameters => _whole.Property("params"u8);

    public RequestId Id => RequestId.From(_whole.Property("id"u8));

    public bool IsRequest => _whole.Property("id"u8).Exists;

    public bool IsResponse => _whole.Property("result"u8).Exists || IsRefusal;

    /// <summary>Whether it is a response that refuses what the server asked for.</summary>
    public bool IsRefusal => _whole.Property("error"u8).Exists;

    /// <exception cref="JsonException">The body is not JSON.</exception>
    public static IncomingMessage Parse(ReadOnlySpan<byte> body) => new(JsonValue.Parse(body));
}
