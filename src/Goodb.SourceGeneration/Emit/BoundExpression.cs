using System;
using System.Globalization;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Writes what a statement binds as the C# expression of the generated method.</summary>
internal static class BoundExpression
{
    public static string Of(SqlBind bind) =>
        bind.Input switch
        {
            PresenceInput x => $"({MethodScope.Identifier(x.Name)} is null ? (bool?)null : true)",
            MapKeyInput x => OfKey(x.Value, x.Type),
            MapValueInput x => OfEntry(x.Value, x.Type),
            RowColumnInput x => OfColumn(x, bind.Type),
            var input => ValueCollectionType.Of(bind.Type.Name) is { } collection
                ? Collection(collection, input, bind)
            : bind.IsList ? List(input, bind.Type)
            : One(input, bind.Type),
        };

    /// <summary>The value that one item of the list gives a column, where the item is <paramref name="item"/>.</summary>
    public static string ItemOf(RowColumnInput input, string item) => item + "." + input.Member;

    /// <summary>What the statement binds for one item of the list, where the item is <paramref name="item"/>.</summary>
    public static string OfItem(SqlBind bind, string item) =>
        bind.Input is RowColumnInput column ? OfItem(column, bind.Type, item) : Of(bind);

    /// <summary>What is bound of one item of the list.</summary>
    public static string OfItem(RowColumnInput input, GoodbType type, string item)
    {
        var read = ItemOf(input, item);

        return input.Converted is { } converted
            ? ValueConversion.Bind(type, read, converted)
            : ValueConversion.Bind(type, read);
    }

    // The values of one member over the items, as they are bound.
    private static string OfColumn(RowColumnInput input, GoodbType type)
    {
        var bound = OfItem(input, type, "x");

        return "global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select("
            + $"{MethodScope.Identifier(input.Parameter)}, static x => {bound}))";
    }

    /// <summary>One value of the type, as it is bound.</summary>
    public static string Single(SqlInput input, GoodbType type) => One(input, type);

    /// <summary>
    /// What a statement of <paramref name="session"/> binds, refused where the column it is assigned to would round it
    /// (079).
    /// </summary>
    public static string Of(SqlBind bind, string session) =>
        bind.Input is LimitableInput { Limit: { } limit }
            ? Within(Of(bind), limit, session)
            : Of(bind);

    /// <summary>The value, refused where the column would round it (079).</summary>
    public static string Within(string value, DecimalLimit limit, string session)
    {
        var member = SymbolDisplay.FormatLiteral(limit.Member, quote: true);

        // What a database has no limit of is held to the most digits that a 'decimal' has.
        var (postgres, sqlite) = (
            limit.PostgreSql ?? new DecimalHeld(TypeSize.MostDigits, "Decimal"),
            limit.Sqlite ?? new DecimalHeld(TypeSize.MostDigits, "Decimal")
        );

        var places = Either(
            session,
            postgres.Places.ToString(CultureInfo.InvariantCulture),
            sqlite.Places.ToString(CultureInfo.InvariantCulture)
        );

        var size = Either(
            session,
            SymbolDisplay.FormatLiteral(postgres.Size, quote: true),
            SymbolDisplay.FormatLiteral(sqlite.Size, quote: true)
        );

        return $"global::Goodb.Abstractions.Mapping.DecimalPlaces.Within({value}, {places}, {member}, {size})";
    }

    private static string Either(string session, string postgres, string sqlite) =>
        postgres == sqlite
            ? postgres
            : $"({session}.Dialect == global::Goodb.Abstractions.Providers.DialectId.PostgreSql ? {postgres} : {sqlite})";

    // One that is missing is sent as an empty list where a condition that asks for it is around what reads it (#423): that
    // condition decides, whatever the list holds.
    private static string List(SqlInput input, GoodbType type)
    {
        var values = input is ParameterInput { IsAskedForInSql: true }
            ? $"({Value(input, type)} ?? [])"
            : Value(input, type);

        return input.Converted is { } list
            ? ValueConversion.BindList(type, values, list.Type)
            : ValueConversion.Bind(type, values);
    }

    // A missing key is sent as any other where a condition that asks for it is around what reads it (#423), as a missing list.
    private static string OfKey(SqlInput input, GoodbType type) =>
        input is ParameterInput { IsAskedForInSql: true }
            ? $"({ClrTypeOf(type)})({One(input, type)} ?? {AnyKey(type)})"
            : OfEntry(input, type);

    // The time that C# holds by default is of no kind, and an instant has one.
    private static string AnyKey(GoodbType type) =>
        type.Name switch
        {
            "String" => "\"\"",
            "DateTime" => "global::System.DateTime.UnixEpoch",
            _ => $"default({ClrTypeOf(type)})",
        };

    // The key or the value of one entry. The writer stores by the type it infers, which has to be that of the map
    // whatever the type of what is bound.
    private static string OfEntry(SqlInput input, GoodbType type) =>
        $"({ClrTypeOf(type)}){One(input, type)}";

    // One value of the type, as the writer of a single value takes it.
    private static string One(SqlInput input, GoodbType type) =>
        input.Converted is { } value
            ? ValueConversion.Bind(type, Source(input, type), value)
            : ValueConversion.Bind(type, Value(input, type));

    // What holds a value of a type of the user. An optional one is left as it is, a class or a struct, which the
    // conversion asks whether it is there. The part of an optional key is read from the key that is there.
    private static string Source(SqlInput input, GoodbType type) =>
        input is ParameterInput parameter
            ? Parameter(parameter, keepsNullable: parameter.Part is null)
            : Value(input, type);

    private static string Value(SqlInput input, GoodbType type) =>
        input switch
        {
            ParameterInput x => Parameter(x),
            SessionInput x => SessionRequirements.ValuesLocal(x.RecordType) + "." + x.Property,
            // A 'with' binding is a local of the method with exactly that name.
            BindingInput x => Of(MethodScope.Identifier(x.Name), x.Part, mayBeMissing: false),
            ConstantInput x => LiteralValue.Of(x, type),
            _ => throw new NotSupportedException($"Unknown value: {input}"),
        };

    /// <summary>The expression of what a parameter binds: itself, or one property of the key it holds.</summary>
    public static string Parameter(ParameterInput input, bool keepsNullable = false) =>
        Of(
            MethodScope.Identifier(input.Name)
                + (input.ReadsValue && !keepsNullable ? ".Value" : ""),
            input.Part,
            input.MayBeMissing
        );

    // The value itself, or one property of the key it holds.
    private static string Of(string value, ReferenceKeyPart? part, bool mayBeMissing) =>
        part is null ? value : value + (mayBeMissing ? "?." : ".") + part.Property;

    // A collection in the form its writer takes: its values as they are, but for those the writer of one value converts.
    private static string Collection(ValueCollectionType collection, SqlInput input, SqlBind bind)
    {
        var value = input switch
        {
            ElementInput single =>
                $"new {collection.ElementClrType}[] {{ {Element(single.Value, GoodbType.From(collection.Element))} }}",
            // A list of a type of the user that goes into a collection of its base.
            _ when input.Converted is { } list => ValueConversion.ListToDatabase(
                Value(input, bind.Type),
                list.Type
            ),
            _ => Value(input, bind.Type),
        };

        return collection.IsMap ? Entries(collection, value) : Values(collection, value);
    }

    // The one value that a collection takes, before what the collection does to its values.
    private static string Element(SqlInput input, GoodbType type) =>
        input.Converted is { } value
            ? ValueConversion.ToDatabase(value.Type, Source(input, type))
            : Value(input, type);

    private static string Values(ValueCollectionType collection, string values)
    {
        var converted =
            collection.Element == "LocalDateTime"
                ? $"{ValueConversion.WallClock}.From({values})"
                : values;

        var isDistinctAsStored =
            collection.IsSet && collection.Element is "DateTime" or "LocalDateTime" or "Time";

        return isDistinctAsStored
            ? $"global::Goodb.Abstractions.Mapping.StoredSet.Distinct({converted})"
            : converted;
    }

    private static string Entries(ValueCollectionType map, string entries)
    {
        var keyed =
            map.Key == "LocalDateTime"
                ? $"{ValueConversion.WallClock}.FromKeys({entries})"
                : entries;

        return map.Element == "LocalDateTime"
            ? $"{ValueConversion.WallClock}.FromValues({keyed})"
            : keyed;
    }

    public static string ClrTypeOf(GoodbType type) =>
        type.Name == "LocalDateTime" ? ValueConversion.WallClock
        : TypeMap.TryMap(type.Name, out var clrType) ? clrType
        : throw new NotSupportedException($"No C# type for {type.Name}.");
}
