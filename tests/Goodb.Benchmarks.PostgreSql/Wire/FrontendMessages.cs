using System.Buffers.Binary;
using System.Text;

namespace Goodb.Benchmarks.PostgreSql.Wire;

/// <summary>
/// Reads what a PostgreSQL client sends, in pieces of any size, and says what it asks for: the statements it runs
/// (each <c>Execute</c> of the extended protocol and each simple <c>Query</c>), apart from the reset of a connection
/// that returns to its pool (<c>DISCARD ALL</c>), and the statements it prepares (a <c>Parse</c> with a name).
/// </summary>
internal sealed class FrontendMessages
{
    private const int SslRequest = 80877103;
    private const int GssRequest = 80877104;
    private const int MaxMessageLength = 16 * 1024 * 1024;

    private readonly List<byte> _pending = [];
    private bool _isStarted;
    private bool _abandoned;

    public Seen Read(ReadOnlySpan<byte> bytes)
    {
        if (_abandoned)
        {
            return new Seen();
        }

        _pending.AddRange(bytes);
        var seen = new Seen();
        var at = 0;

        while (true)
        {
            var header = _isStarted ? 1 : 0;

            if (_pending.Count - at < header + 4)
            {
                break;
            }

            var length = ReadInt32(at + header);

            if (length < 4 || length > MaxMessageLength)
            {
                // Encrypted (TLS/GSS) or non-PostgreSQL stream: stop buffering so memory stays bounded.
                _abandoned = true;
                _pending.Clear();

                return seen;
            }

            if (_pending.Count - at < header + length)
            {
                break;
            }

            if (_isStarted)
            {
                seen = Add(seen, at, length);
            }
            else
            {
                var code = length >= 8 ? ReadInt32(at + 4) : 0;
                _isStarted = code is not (SslRequest or GssRequest);
            }

            at += header + length;
        }

        _pending.RemoveRange(0, at);

        return seen;
    }

    private Seen Add(Seen seen, int at, int length)
    {
        var body = at + 5;

        return (char)_pending[at] switch
        {
            'E' => seen with { Statements = seen.Statements + 1 },
            'Q' when Starts(body, length - 4, "DISCARD") => seen with { Resets = seen.Resets + 1 },
            'Q' => seen with { Statements = seen.Statements + 1 },
            // The name of the statement comes first, ended by a zero.
            'P' when length > 4 && _pending[body] != 0 => seen with
            {
                Prepared = seen.Prepared + 1,
            },
            _ => seen,
        };
    }

    private bool Starts(int at, int length, string text) =>
        length >= text.Length
        && Encoding.ASCII.GetString([.. _pending.GetRange(at, text.Length)]) == text;

    private int ReadInt32(int at) =>
        BinaryPrimitives.ReadInt32BigEndian([
            _pending[at],
            _pending[at + 1],
            _pending[at + 2],
            _pending[at + 3],
        ]);
}

/// <summary>What a piece of a conversation asked for.</summary>
internal readonly record struct Seen(int Statements, int Resets, int Prepared);
