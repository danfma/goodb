using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Writes the C# that reads a column, which a collection of values (037) does differently from one value.</summary>
internal static class ColumnRead
{
    private const string Codec = "global::Goodb.Abstractions.Mapping.ValueCollectionJson";

    private const string WallClock = "global::Goodb.Abstractions.Mapping.WallClockDateTime";

    private const string KeyedSet = "global::Goodb.Abstractions.Querying.KeyedSet";

    private const string EqualityComparer = "global::System.Collections.Generic.EqualityComparer";

    /// <summary>The expression that reads the column of the row at <paramref name="ordinal"/>, which is not NULL.</summary>
    public static string FromRow(string dslType, string clrType, int ordinal) =>
        ValueCollectionType.Of(dslType) switch
        {
            null => ValueConversion.Read(dslType, $"reader.GetValue<{clrType}>({ordinal})"),
            { IsMap: true } map => Entries(map, $"reader.GetValue<string>({ordinal})"),
            { } collection => Values(
                collection,
                $"reader.GetArray<{collection.ElementClrType}>({ordinal})"
            ),
        };

    /// <summary>
    /// The expression that reads a collection that travels as the JSON <paramref name="text"/>, as an element of a
    /// collection of entities does.
    /// </summary>
    public static string FromText(ValueCollectionType collection, string text) =>
        collection.IsMap
            ? Entries(collection, text)
            : Values(collection, $"{Codec}.ReadArray<{collection.ElementClrType}>({text})");

    private static string Values(ValueCollectionType collection, string array)
    {
        var values =
            collection.Element == "LocalDateTime" ? $"{WallClock}.FromStored({array})" : array;

        var element = collection.ElementClrType;

        return collection.IsSet
            ? $"new {KeyedSet}<{element}>({values}, {EqualityComparer}<{element}>.Default)"
            : values;
    }

    private static string Entries(ValueCollectionType map, string text)
    {
        var entries = $"{Codec}.ReadMap<{map.KeyClrType}, {map.ElementClrType}>({text})";

        var keyed = map.Key == "LocalDateTime" ? $"{WallClock}.FromStoredKeys({entries})" : entries;

        return map.Element == "LocalDateTime" ? $"{WallClock}.FromStoredValues({keyed})" : keyed;
    }
}
