using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Goodb.Abstractions.Mapping;

namespace Goodb.Core.Persistence.Logging;

/// <summary>How the value of a parameter is written in the log, cut at <see cref="Limit"/> characters.</summary>
internal static class ParameterText
{
    private const int Limit = 200;

    private const string Null = "null";

    public static string Of(object? value) =>
        value switch
        {
            null or DBNull => Null,
            string text => Quoted(text),
            char character => Quoted(character.ToString()),
            byte[] bytes => Binary(bytes),
            bool truth => truth ? "true" : "false",
            DateTime instant => instant.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
            WallClockDateTime wallClock => Of(wallClock.Value),
            IFormattable formattable => Cut(
                formattable.ToString(null, CultureInfo.InvariantCulture)
            ),
            _ => Cut(value.ToString() ?? Null),
        };

    public static string List<T>(IReadOnlyCollection<T> values) =>
        Items('[', ']', values, static (text, item) => text.Append(Of(item)));

    public static string Map<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> entries)
        where TKey : notnull =>
        Items(
            '{',
            '}',
            entries,
            static (text, entry) => text.Append(Of(entry.Key)).Append(": ").Append(Of(entry.Value))
        );

    private static string Items<T>(
        char opening,
        char closing,
        IReadOnlyCollection<T> items,
        Action<StringBuilder, T> write
    )
    {
        var text = new StringBuilder().Append(opening);

        foreach (var item in items)
        {
            if (text.Length > 1)
            {
                text.Append(", ");
            }

            if (text.Length > Limit)
            {
                text.Append(CultureInfo.InvariantCulture, $"… ({items.Count} items)");
                break;
            }

            write(text, item);
        }

        return text.Append(closing).ToString();
    }

    // Line breaks are written as their escapes, so that a value cannot pass for another entry of a text log.
    private static string Quoted(string text) =>
        text.Length <= Limit
            ? $"'{OneLine(text)}'"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"'{OneLine(text[..CutAt(text)])}…' ({text.Length} characters)"
            );

    private static string Cut(string text) =>
        text.Length <= Limit ? OneLine(text) : OneLine(text[..CutAt(text)]) + "…";

    // Not between the two halves of a character outside the basic plane.
    private static int CutAt(string text) =>
        char.IsHighSurrogate(text[Limit - 1]) ? Limit - 1 : Limit;

    private static string OneLine(string text) =>
        text.Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\u0085", "\\u0085", StringComparison.Ordinal)
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal);

    // Two characters of hexadecimal for each byte.
    private static string Binary(byte[] bytes) =>
        bytes.Length <= Limit / 2
            ? "0x" + Convert.ToHexString(bytes)
            : string.Create(
                CultureInfo.InvariantCulture,
                $"0x{Convert.ToHexString(bytes, 0, Limit / 2)}… ({bytes.Length} bytes)"
            );
}
