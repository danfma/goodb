using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Goodb.LanguageServer.Protocol;

/// <summary>
/// Writes messages to a stream, each in one write and behind the header of its length. Any thread may write.
/// </summary>
internal sealed class MessageWriter : IDisposable
{
    private readonly Stream _output;
    private readonly Lock _gate = new();
    private readonly ArrayBufferWriter<byte> _body = new();
    private readonly ArrayBufferWriter<byte> _message = new();
    private readonly Utf8JsonWriter _json;

    public MessageWriter(Stream output)
    {
        _output = output;
        _json = new Utf8JsonWriter(_body);
    }

    /// <summary>Answers a request with what <paramref name="result"/> writes, one JSON value.</summary>
    public void Respond(RequestId id, Action<Utf8JsonWriter> result) =>
        Write(json =>
        {
            json.WritePropertyName("id"u8);
            json.WriteRawValue(id.Raw.Span);
            json.WritePropertyName("result"u8);
            result(json);
        });

    public void Refuse(RequestId id, ErrorCode code, string reason) =>
        Write(json =>
        {
            json.WritePropertyName("id"u8);
            json.WriteRawValue(id.Raw.Span);
            json.WriteStartObject("error"u8);
            json.WriteNumber("code"u8, (int)code);
            json.WriteString("message"u8, reason);
            json.WriteEndObject();
        });

    /// <summary>Asks the client for something, with what <paramref name="parameters"/> writes, if it takes any.</summary>
    public void Request(string id, string method, Action<Utf8JsonWriter>? parameters = null) =>
        Write(json =>
        {
            json.WriteString("id"u8, id);
            json.WriteString("method"u8, method);

            // A request that takes none has no such property, and not a null one.
            if (parameters is not null)
            {
                json.WritePropertyName("params"u8);
                parameters(json);
            }
        });

    /// <summary>Tells the client something, with what <paramref name="parameters"/> writes, one JSON value.</summary>
    public void Notify(string method, Action<Utf8JsonWriter> parameters) =>
        Write(json =>
        {
            json.WriteString("method"u8, method);
            json.WritePropertyName("params"u8);
            parameters(json);
        });

    public void Dispose() => _json.Dispose();

    private void Write(Action<Utf8JsonWriter> content)
    {
        lock (_gate)
        {
            WriteBody(content);
            Send();
        }
    }

    private void WriteBody(Action<Utf8JsonWriter> content)
    {
        _body.ResetWrittenCount();
        _json.Reset();
        _json.WriteStartObject();
        _json.WriteString("jsonrpc"u8, "2.0"u8);
        content(_json);
        _json.WriteEndObject();
        _json.Flush();
    }

    private void Send()
    {
        _message.ResetWrittenCount();
        Encoding.ASCII.GetBytes($"Content-Length: {_body.WrittenCount}\r\n\r\n", _message);
        _message.Write(_body.WrittenSpan);

        _output.Write(_message.WrittenSpan);
        _output.Flush();
    }
}
