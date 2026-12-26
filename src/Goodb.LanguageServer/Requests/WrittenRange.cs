using System.Text.Json;
using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Requests;

/// <summary>A range as the protocol writes it.</summary>
internal static class WrittenRange
{
    public static void Write(Utf8JsonWriter json, ReadOnlySpan<byte> name, TextRange range)
    {
        json.WriteStartObject(name);
        Write(json, "start"u8, range.Start);
        Write(json, "end"u8, range.End);
        json.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter json, ReadOnlySpan<byte> name, TextPosition position)
    {
        json.WriteStartObject(name);
        json.WriteNumber("line"u8, position.Line);
        json.WriteNumber("character"u8, position.Character);
        json.WriteEndObject();
    }
}
