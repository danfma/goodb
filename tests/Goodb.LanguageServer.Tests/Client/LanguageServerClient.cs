using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Goodb.LanguageServer.Tests.Client;

/// <summary>A client of the protocol over two streams: what an editor writes, and what it reads.</summary>
internal sealed class LanguageServerClient
{
    public const string Diagnostics = "textDocument/publishDiagnostics";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly Stream _toServer;
    private readonly Channel<JsonObject> _received = Channel.CreateUnbounded<JsonObject>();

    private int _requests;

    public LanguageServerClient(Stream toServer, Stream fromServer)
    {
        _toServer = toServer;

        new Thread(() => Receive(fromServer)) { IsBackground = true }.Start();
    }

    /// <summary>Every message that was taken from the server, in the order it came.</summary>
    public List<JsonObject> Taken { get; } = [];

    public void Send(JsonObject message) => SendRaw(Framed(message));

    public void SendRaw(byte[] bytes)
    {
        _toServer.Write(bytes);
        _toServer.Flush();
    }

    public void Notify(string method, JsonNode? parameters) =>
        Send(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters,
            }
        );

    public async Task<JsonObject> Request(string method, JsonNode? parameters = null)
    {
        var id = ++_requests;

        Send(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters,
            }
        );

        return await Next(x =>
            x["method"] is null && x["id"] is JsonValue answered && answered.ToString() == $"{id}"
        );
    }

    /// <summary>The next message that <paramref name="isWanted"/>; those before it are taken too.</summary>
    public async Task<JsonObject> Next(Func<JsonObject, bool> isWanted)
    {
        using var deadline = new CancellationTokenSource(Patience);

        while (true)
        {
            var message = await _received.Reader.ReadAsync(deadline.Token);
            Taken.Add(message);

            if (isWanted(message))
            {
                return message;
            }
        }
    }

    /// <summary>What comes until nothing does for <paramref name="quiet"/>.</summary>
    public async Task<List<JsonObject>> Drain(TimeSpan quiet)
    {
        var drained = new List<JsonObject>();

        while (true)
        {
            using var deadline = new CancellationTokenSource(quiet);

            try
            {
                var message = await _received.Reader.ReadAsync(deadline.Token);
                Taken.Add(message);
                drained.Add(message);
            }
            catch (Exception exception)
                when (exception is OperationCanceledException or ChannelClosedException)
            {
                return drained;
            }
        }
    }

    public static byte[] Framed(JsonNode message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());

        return [.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body];
    }

    private void Receive(Stream fromServer)
    {
        try
        {
            while (ReadBody(fromServer) is { } body)
            {
                _received.Writer.TryWrite(JsonNode.Parse(body)!.AsObject());
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The server is gone.
        }
        finally
        {
            _received.Writer.TryComplete();
        }
    }

    private static byte[]? ReadBody(Stream stream)
    {
        var header = new StringBuilder();

        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            var next = stream.ReadByte();

            if (next < 0)
            {
                return null;
            }

            header.Append((char)next);
        }

        var length = int.Parse(
            header.ToString().Split(':')[1].Trim(),
            System.Globalization.CultureInfo.InvariantCulture
        );

        var body = new byte[length];
        stream.ReadExactly(body);

        return body;
    }
}
