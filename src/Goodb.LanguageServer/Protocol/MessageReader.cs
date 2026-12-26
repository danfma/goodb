using System.Globalization;
using System.Text;
using Goodb.LanguageServer.Logging;

namespace Goodb.LanguageServer.Protocol;

/// <summary>
/// Takes the bodies of the messages out of a stream, each behind a header with its length. What is not a header is passed
/// over until the next one, so that a broken message does not take the following ones with it.
/// </summary>
internal sealed class MessageReader(BufferedStream input, IServerLog log)
{
    private const string LengthHeader = "Content-Length:";
    private const int MaxLineLength = 1024;
    private const int MaxBodyLength = 256 * 1024 * 1024;

    /// <summary>The next body, or <see langword="null"/> when the stream has ended.</summary>
    public byte[]? Read()
    {
        while (ReadHeader() is { } length)
        {
            if (length <= MaxBodyLength)
            {
                return ReadBody(new byte[length]);
            }

            log.Write($"a message of {length} bytes is passed over");
            PassOver(length);
        }

        return null;
    }

    private byte[]? ReadBody(byte[] body) =>
        input.ReadAtLeast(body, body.Length, throwOnEndOfStream: false) == body.Length
            ? body
            : null;

    private void PassOver(long length)
    {
        var buffer = new byte[64 * 1024];
        var left = length;

        while (
            left > 0
            && input.Read(buffer, 0, (int)Math.Min(left, buffer.Length)) is > 0 and var read
        )
        {
            left -= read;
        }
    }

    // The length that a block of header lines gives; null at the end of the stream.
    private long? ReadHeader()
    {
        var length = default(long?);

        while (ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                length = LengthOf(line) ?? length;
            }
            else if (length is not null)
            {
                return length;
            }
        }

        return null;
    }

    // Looked for inside the line: the body of a message with a broken header has no line end, and the next header
    // follows it.
    private static long? LengthOf(string line)
    {
        var start = line.LastIndexOf(LengthHeader, StringComparison.OrdinalIgnoreCase);

        return
            start >= 0
            && long.TryParse(
                line.AsSpan(start + LengthHeader.Length).Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var length
            )
            ? length
            : null;
    }

    // Without its end; of a line that is too long, the last part.
    private string? ReadLine()
    {
        var line = new StringBuilder();

        while (input.ReadByte() is >= 0 and var next)
        {
            if (next == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            if (line.Length == MaxLineLength)
            {
                line.Remove(0, MaxLineLength / 2);
            }

            line.Append((char)next);
        }

        return null;
    }
}
