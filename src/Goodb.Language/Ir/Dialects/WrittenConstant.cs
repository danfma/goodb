using System;
using System.Globalization;
using System.Text;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The text of a constant inside a collection of values, where it is written into a statement instead of bound: the
/// JSON that the providers store (037), which is one for every database.
/// </summary>
internal static class WrittenConstant
{
    private const string MomentFormat = "yyyy-MM-dd HH:mm:ss.ffffff";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The JSON of the value.</summary>
    public static string Json(SqlInput input, string type) =>
        input is NumberConstant && type != "Decimal" || input is BooleanConstant
            ? Content(input, type)
            : "\"" + Escaped(Content(input, type)) + "\"";

    /// <summary>The name that the value has as a key of a <c>Map</c>, which is its JSON without the quotes.</summary>
    public static string Key(SqlInput input, string type) => Content(input, type);

    private static string Content(SqlInput input, string type) =>
        input switch
        {
            TextConstant x => x.Text,
            CharConstant x => x.Value.ToString(),
            BooleanConstant x => x.Value ? "1" : "0",
            NumberConstant x when type == "Decimal" => decimal.Parse(
                    x.Text,
                    NumberStyles.Float,
                    Invariant
                )
                .ToString(Invariant),
            NumberConstant x when type is "Byte" or "Short" or "Int" or "Long" => long.Parse(
                    x.Text,
                    Invariant
                )
                .ToString(Invariant),
            UuidConstant x => x.Value.ToString("D").ToUpperInvariant(),
            InstantConstant x => new DateTime(x.Ticks).ToString(MomentFormat, Invariant),
            LocalDateTimeConstant x => new DateTime(x.Ticks).ToString(MomentFormat, Invariant),
            DateConstant x => x.Value.ToString("yyyy-MM-dd", Invariant),
            TimeConstant x => Time(x.Ticks),
            _ => throw new NotSupportedException(
                $"No value of {type} in a collection is written for {input.GetType().Name}."
            ),
        };

    private static string Time(long ticks)
    {
        var stored = ticks - (ticks % (TimeSpan.TicksPerMillisecond / 1000));
        var format = stored % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff";

        return new DateTime(stored).ToString(format, Invariant);
    }

    // As the writer of the providers escapes a text, so that the same value is the same JSON wherever it comes from.
    private static string Escaped(string text)
    {
        var json = new StringBuilder(text.Length);

        foreach (var x in text)
        {
            json.Append(
                x switch
                {
                    '\\' => "\\\\",
                    '\b' => "\\b",
                    '\f' => "\\f",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    '"' or '&' or '\'' or '+' or '<' or '>' or '`' or < ' ' or > '~' => "\\u"
                        + ((int)x).ToString("X4", Invariant),
                    _ => x.ToString(),
                }
            );
        }

        return json.ToString();
    }
}
