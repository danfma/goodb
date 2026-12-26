using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.SourceGeneration.Ir;
using Goodb.StoredValues;

namespace Goodb.Migrations.Changes;

/// <summary>The constant of a data statement as the value that the generated code would bind.</summary>
internal static class StatementConstant
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Gives what <paramref name="write"/> makes of the value, with its type.</summary>
    /// <param name="input">The constant.</param>
    /// <param name="type">The name of the type that it is bound as.</param>
    /// <param name="write">What is done with the value.</param>
    public static string As(SqlInput input, string type, IValueText write) =>
        (input, type) switch
        {
            (TextConstant x, _) => write.Of(x.Text),
            (CharConstant x, _) => write.Of(x.Value),
            (BooleanConstant x, _) => write.Of(x.Value),
            (NumberConstant x, "Byte") => write.Of(byte.Parse(x.Text, Invariant)),
            (NumberConstant x, "Short") => write.Of(short.Parse(x.Text, Invariant)),
            (NumberConstant x, "Int") => write.Of(int.Parse(x.Text, Invariant)),
            (NumberConstant x, "Long") => write.Of(long.Parse(x.Text, Invariant)),
            (NumberConstant x, "Float") => write.Of(
                float.Parse(x.Text, NumberStyles.Float, Invariant)
            ),
            (NumberConstant x, "Double") => write.Of(
                double.Parse(x.Text, NumberStyles.Float, Invariant)
            ),
            (NumberConstant x, "Decimal") => write.Of(
                decimal.Parse(x.Text, NumberStyles.Float, Invariant)
            ),
            (UuidConstant x, _) => write.Of(x.Value),
            (InstantConstant x, _) => write.Of(new DateTime(x.Ticks, DateTimeKind.Utc)),
            (LocalDateTimeConstant x, _) => write.Of(
                WallClockDateTime.From(new DateTime(x.Ticks, DateTimeKind.Unspecified))
            ),
            (DateConstant x, _) => write.Of(DateOnly.FromDateTime(x.Value)),
            (TimeConstant x, _) => write.Of(new TimeOnly(x.Ticks)),
            _ => throw new NotSupportedException(
                $"No value of {type} is written for {input.GetType().Name}."
            ),
        };
}

/// <summary>A text made from a value, whatever its type.</summary>
internal interface IValueText
{
    string Of<T>(T value);
}

/// <summary>The text that names a value as the key of a <c>Map</c>, on every database.</summary>
internal sealed class MapKeyText : IValueText
{
    public static readonly MapKeyText Instance = new();

    public string Of<T>(T value) => ValueCollectionJson.Key(value);
}

/// <summary>The JSON of a value, on every database.</summary>
internal sealed class JsonValueText : IValueText
{
    public static readonly JsonValueText Instance = new();

    public string Of<T>(T value) => ValueCollectionJson.Value(value);
}
