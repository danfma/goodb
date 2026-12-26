using System.Text;

namespace Goodb.LanguageServer.Protocol;

/// <summary>What a response repeats of its request: a number or a text, kept as the client wrote it.</summary>
internal readonly record struct RequestId
{
    private RequestId(byte[] raw) => Raw = raw;

    public ReadOnlyMemory<byte> Raw { get; }

    /// <summary>The id of an answer to a message whose own cannot be read.</summary>
    public static RequestId Unknown { get; } = new("null"u8.ToArray());

    /// <summary>The id of a request of the server, which is a text.</summary>
    /// <param name="id">A name that is written in JSON as it is.</param>
    public bool Is(string id) => Raw.Span.SequenceEqual(Encoding.UTF8.GetBytes($"\"{id}\""));

    /// <summary>Whether it is a text that starts so.</summary>
    /// <param name="start">A name that is written in JSON as it is.</param>
    public bool StartsAs(string start) => Raw.Span.StartsWith(Encoding.UTF8.GetBytes($"\"{start}"));

    /// <summary>The id of a request, or <see cref="Unknown"/> when it is neither a number nor a text.</summary>
    public static RequestId From(JsonValue value) =>
        value.IsNumber || value.IsText ? new RequestId(value.Raw.ToArray()) : Unknown;

    // By what was written: a cancellation repeats the id of its request.
    public bool Equals(RequestId other) => Raw.Span.SequenceEqual(other.Raw.Span);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Raw.Span);

        return hash.ToHashCode();
    }
}
