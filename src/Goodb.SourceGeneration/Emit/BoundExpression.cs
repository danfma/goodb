using System;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Writes what a statement binds as the C# expression of the generated method.</summary>
internal static class BoundExpression
{
    private const string Codec = "global::Goodb.Abstractions.Mapping.ValueCollectionJson";

    public static string Of(SqlBind bind) =>
        bind.Input switch
        {
            MapKeyInput x => $"{Codec}.Key<{ClrTypeOf(x.Type)}>({One(x.Value, x.Type)})",
            MapValueInput x => $"{Codec}.Value<{ClrTypeOf(x.Type)}>({One(x.Value, x.Type)})",
            var input => ValueCollectionType.Of(bind.Type.Name) is { } collection
                ? Collection(collection, input, bind)
                : ValueConversion.Bind(bind.Type, Value(input, bind.Type)),
        };

    // One value of the type, as the writer of a single value takes it.
    private static string One(SqlInput input, GoodbType type) =>
        ValueConversion.Bind(type, Value(input, type));

    private static string Value(SqlInput input, GoodbType type) =>
        input switch
        {
            ParameterInput x => Parameter(x),
            SessionInput x => SessionRequirements.ValuesLocal(x.RecordType) + "." + x.Property,
            // A 'with' binding is a local of the method with exactly that name.
            BindingInput x => Of(MethodScope.Identifier(x.Name), x.Part),
            ConstantInput x => LiteralValue.Of(x, type),
            _ => throw new NotSupportedException($"Unknown value: {input}"),
        };

    /// <summary>The expression of what a parameter binds: itself, or one property of the key it holds.</summary>
    public static string Parameter(ParameterInput input) =>
        Of(MethodScope.Identifier(input.Name) + (input.ReadsValue ? ".Value" : ""), input.Part);

    // The value itself, or one property of the key it holds.
    private static string Of(string value, ReferenceKeyPart? part) =>
        part is null ? value : value + "." + part.Property;

    // A collection in the form its writer takes: its values as they are, but for those the writer of one value converts.
    private static string Collection(ValueCollectionType collection, SqlInput input, SqlBind bind)
    {
        var value = input is ElementInput single
            ? $"new {collection.ElementClrType}[] {{ {Value(single.Value, GoodbType.From(collection.Element))} }}"
            : Value(input, bind.Type);

        return collection.IsMap ? Entries(collection, value) : Values(collection, value);
    }

    private static string Values(ValueCollectionType collection, string values) =>
        collection.Element switch
        {
            "LocalDateTime" => ValueConversion.WallClock
                + (collection.IsSet ? ".FromSet(" : ".FromElements(")
                + values
                + ")",
            "DateTime" when collection.IsSet =>
                $"global::Goodb.Abstractions.Mapping.UtcInstant.Distinct({values})",
            "Time" when collection.IsSet =>
                $"global::Goodb.Abstractions.Mapping.StoredTime.Distinct({values})",
            _ => values,
        };

    private static string Entries(ValueCollectionType map, string entries)
    {
        var keyed =
            map.Key == "LocalDateTime"
                ? $"{ValueConversion.WallClock}.FromKeys({entries})"
                : entries;

        var converted =
            map.Element == "LocalDateTime"
                ? $"{ValueConversion.WallClock}.FromValues({keyed})"
                : keyed;

        return $"{Codec}.Map({converted})";
    }

    private static string ClrTypeOf(GoodbType type) =>
        type.Name == "LocalDateTime" ? ValueConversion.WallClock
        : TypeMap.TryMap(type.Name, out var clrType) ? clrType
        : throw new NotSupportedException($"No C# type for {type.Name}.");
}
