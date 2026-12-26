using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Writes the C# that reads a column, which a collection of values (037) does differently from one value.</summary>
internal static class ColumnRead
{
    private const string WallClock = "global::Goodb.Abstractions.Mapping.WallClockDateTime";

    private const string KeyedSet = "global::Goodb.Abstractions.Querying.KeyedSet";

    private const string EqualityComparer = "global::System.Collections.Generic.EqualityComparer";

    /// <summary>The expression that reads the column of the row at <paramref name="ordinal"/>, which is not NULL.</summary>
    public static string FromRow(
        string dslType,
        string clrType,
        int ordinal,
        CSharpType? converted = null
    ) =>
        converted is not null
            ? ValueConversion.FromDatabase(
                converted,
                FromRow(dslType, converted.DatabaseTypeName, ordinal)
            )
            : ValueCollectionType.Of(dslType) switch
            {
                null => ValueConversion.Read(dslType, $"reader.GetValue<{clrType}>({ordinal})"),
                { IsMap: true } map => Entries(
                    map,
                    $"reader.GetMap<{map.KeyClrType}, {map.ElementClrType}>({ordinal})"
                ),
                { } collection => Values(
                    collection,
                    $"reader.GetArray<{collection.ElementClrType}>({ordinal})"
                ),
            };

    /// <summary>
    /// The expression for the collection that an <paramref name="element"/> of a column holds, as one of a collection of
    /// entities does.
    /// </summary>
    public static string FromElement(ValueCollectionType collection, string element) =>
        collection.IsMap ? Entries(collection, element) : Values(collection, element);

    private static string Values(ValueCollectionType collection, string array)
    {
        var values =
            collection.Element == "LocalDateTime" ? $"{WallClock}.FromStored({array})" : array;

        var element = collection.ElementClrType;

        return collection.IsSet
            ? $"new {KeyedSet}<{element}>({values}, {EqualityComparer}<{element}>.Default)"
            : values;
    }

    private static string Entries(ValueCollectionType map, string entries)
    {
        var keyed = map.Key == "LocalDateTime" ? $"{WallClock}.FromStoredKeys({entries})" : entries;

        return map.Element == "LocalDateTime" ? $"{WallClock}.FromStoredValues({keyed})" : keyed;
    }
}
