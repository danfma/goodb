using System.Text;
using System.Text.Json;

namespace Goodb.LanguageServer.Protocol;

/// <summary>A value of a well-formed JSON text, read where it stands. It is nothing where a property is missing.</summary>
internal readonly ref struct JsonValue
{
    private readonly ReadOnlySpan<byte> _utf8;

    private JsonValue(ReadOnlySpan<byte> utf8) => _utf8 = utf8;

    public bool Exists => !_utf8.IsEmpty;

    public bool IsObject => Exists && _utf8[0] == '{';

    public bool IsArray => Exists && _utf8[0] == '[';

    public bool IsText => Exists && _utf8[0] == '"';

    public bool IsNull => _utf8.SequenceEqual("null"u8);

    public bool IsTrue => _utf8.SequenceEqual("true"u8);

    public bool IsNumber => Exists && (_utf8[0] == '-' || char.IsAsciiDigit((char)_utf8[0]));

    /// <summary>The value as it is written.</summary>
    public ReadOnlySpan<byte> Raw => _utf8;

    /// <summary>The value of the property, or nothing when this is not an object that has it.</summary>
    public JsonValue Property(ReadOnlySpan<byte> name)
    {
        if (!IsObject)
        {
            return default;
        }

        var reader = new Utf8JsonReader(_utf8);
        reader.Read();

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isNamed = reader.ValueTextEquals(name);
            reader.Read();
            var start = (int)reader.TokenStartIndex;
            reader.Skip();

            if (isNamed)
            {
                return new JsonValue(_utf8[start..(int)reader.BytesConsumed]);
            }
        }

        return default;
    }

    /// <summary>The values of an array, one by one.</summary>
    /// <exception cref="MalformedMessageException">It is not an array.</exception>
    public ElementEnumerator GetEnumerator() =>
        Exists && _utf8[0] == '['
            ? new ElementEnumerator(_utf8)
            : throw new MalformedMessageException("an array is missing");

    /// <exception cref="MalformedMessageException">It is not a text.</exception>
    public string Text() =>
        IsText ? Unescape(_utf8[1..^1]) : throw new MalformedMessageException("a text is missing");

    /// <exception cref="MalformedMessageException">It is not an integer of 32 bits.</exception>
    public int Integer()
    {
        var reader = new Utf8JsonReader(_utf8);

        return IsNumber && reader.Read() && reader.TryGetInt32(out var value)
            ? value
            : throw new MalformedMessageException("an integer is missing");
    }

    /// <summary>The whole of <paramref name="utf8"/>.</summary>
    /// <exception cref="JsonException">The text is not one JSON value.</exception>
    public static JsonValue Parse(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8);

        while (reader.Read()) { }

        return new JsonValue(utf8[SkipWhiteSpace(utf8)..]);
    }

    // Utf8JsonReader.GetString refuses half of a surrogate pair, and an edit that is refused leaves the document
    // different from the editor's. A .NET string holds the half as it is.
    private static string Unescape(ReadOnlySpan<byte> escaped)
    {
        var next = escaped.IndexOf((byte)'\\');

        if (next < 0)
        {
            return Encoding.UTF8.GetString(escaped);
        }

        var text = new StringBuilder(escaped.Length);
        var rest = escaped;

        while (next >= 0)
        {
            text.Append(Encoding.UTF8.GetString(rest[..next]));
            var isCodeUnit = rest[next + 1] == 'u';
            text.Append(isCodeUnit ? CodeUnit(rest.Slice(next + 2, 4)) : Escaped(rest[next + 1]));
            rest = rest[(next + (isCodeUnit ? 6 : 2))..];
            next = rest.IndexOf((byte)'\\');
        }

        return text.Append(Encoding.UTF8.GetString(rest)).ToString();
    }

    private static char CodeUnit(ReadOnlySpan<byte> digits)
    {
        var bytes = (stackalloc byte[2]);
        Convert.FromHexString(digits, bytes, out _, out _);

        return (char)((bytes[0] << 8) | bytes[1]);
    }

    private static char Escaped(byte letter) =>
        letter switch
        {
            (byte)'n' => '\n',
            (byte)'r' => '\r',
            (byte)'t' => '\t',
            (byte)'b' => '\b',
            (byte)'f' => '\f',
            _ => (char)letter,
        };

    private static int SkipWhiteSpace(ReadOnlySpan<byte> utf8) =>
        utf8.IndexOfAnyExcept(" \t\r\n"u8);

    /// <summary>Goes over the values of an array.</summary>
    public ref struct ElementEnumerator
    {
        private readonly ReadOnlySpan<byte> _array;
        private Utf8JsonReader _reader;

        public ElementEnumerator(ReadOnlySpan<byte> array)
        {
            _array = array;
            _reader = new Utf8JsonReader(array);
            _reader.Read();
        }

        public JsonValue Current { get; private set; }

        public bool MoveNext()
        {
            _reader.Read();

            if (_reader.TokenType == JsonTokenType.EndArray)
            {
                return false;
            }

            var start = (int)_reader.TokenStartIndex;
            _reader.Skip();
            Current = new JsonValue(_array[start..(int)_reader.BytesConsumed]);

            return true;
        }
    }
}
