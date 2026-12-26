using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Writes the C# of a shaped result: the materializer, the records and the readers of its collections.</summary>
internal static class ShapeWriter
{
    private const string ReadOnlyList = "global::System.Collections.Generic.IReadOnlyList";

    private const string ReadOnlySet = "global::System.Collections.Generic.IReadOnlySet";

    private const string KeyedSet = "global::Goodb.Abstractions.Querying.KeyedSet";

    private const string Dictionary = "global::System.Collections.Generic.Dictionary";

    private const string ReadOnlyDictionary =
        "global::System.Collections.Generic.IReadOnlyDictionary";

    private const string CollectionReader = "global::Goodb.Abstractions.Querying.ICollectionReader";

    public static string Materializer(ShapePlan plan) => $"static reader => {Value(plan.Result)}";

    /// <summary>The declarations of the records, or null without any.</summary>
    public static string? Records(ShapePlan plan) =>
        plan.Records.Count > 0 ? string.Join("\n", plan.Records.Select(Record)) : null;

    /// <summary>The readers of the collections and their comparers, or null without any.</summary>
    public static string? Declarations(ShapePlan plan) =>
        plan.Declarations.Count > 0
            ? string.Join("\n", plan.Declarations.Select(Declaration))
            : null;

    private static string Record(RecordPlan record)
    {
        var members = record.Members.Select(x => $"{Type(x.Type)} {Naming.ToPascalCase(x.Name)}");

        return $"public sealed partial record {record.Name}({string.Join(", ", members)});";
    }

    private static string Type(ResultType type) =>
        type switch
        {
            NamedResultType x => x.IsNullable ? x.Name + "?" : x.Name,
            ListResultType x => $"{ReadOnlyList}<{Type(x.Element)}>",
            SetResultType x => $"{ReadOnlySet}<{Type(x.Element)}>",
            MapResultType x => $"{ReadOnlyDictionary}<{x.Key}, {Type(x.Element)}>",
            _ => throw new System.NotSupportedException($"Unknown result type: {type}"),
        };

    private static string Value(ResultValue value) =>
        value switch
        {
            RowRead x => Row(x),
            RowIsNull x => $"reader.IsNull({x.Ordinal})",
            ElementRead x => Element(x),
            ElementIsNull x => $"column{x.Column}[i] is null",
            CollectionValue x =>
                $"{MethodScope.CollectionReaderPrefix + x.Reader}(reader.GetCollection({x.Ordinal}))",
            Construction x => Construct(x),
            EntityConstruction x => Entity(x),
            PresentValue x => $"{Value(x.IsAbsent)} ? null : {Value(x.Value)}",
            _ => throw new System.NotSupportedException($"Unknown result value: {value}"),
        };

    private static string Row(RowRead value)
    {
        var read = ColumnRead.FromRow(value.Type.Name, value.ClrType, value.Ordinal, value.CSharp);

        return value.CanBeNull ? $"reader.IsNull({value.Ordinal}) ? null : {read}" : read;
    }

    private static string Element(ElementRead element)
    {
        var value = $"column{element.Column}[i]";

        if (ValueCollectionType.Of(element.Type.Name) is { } collection)
        {
            var read = ColumnRead.FromElement(collection, value + "!");

            // Reached through an optional reference, there may be no collection to read.
            return element.Presence == ColumnPresence.Optional
                ? $"{value} is null ? null : {read}"
                : read;
        }

        if (element.CSharp is { } converted)
        {
            return ConvertedElement(element, converted, value);
        }

        return element.Presence switch
        {
            ColumnPresence.Always => ValueConversion.Read(element.Type, value),
            ColumnPresence.Optional => ValueConversion.Read(element.Type, value, isNullable: true),
            _ => ValueConversion.Read(element.Type, Present(element, value)),
        };
    }

    // A value of a type of the user (045). The converter is given no NULL.
    private static string ConvertedElement(ElementRead element, CSharpType converted, string value)
    {
        if (element.Presence == ColumnPresence.Optional)
        {
            var present = ValueConversion.FromDatabase(
                converted,
                ValueConversion.Read(element.Type, "__present")
            );

            return $"{value} switch {{ {{ }} __present => {present}, _ => ({converted.TypeName}?)null }}";
        }

        var held = element.Presence == ColumnPresence.Always ? value : Present(element, value);

        return ValueConversion.FromDatabase(converted, ValueConversion.Read(element.Type, held));
    }

    // A value that is there because its owner is.
    private static string Present(ElementRead element, string value) =>
        element.Type.IsHeldByReference ? value + "!" : value + "!.Value";

    private static string Construct(Construction construction)
    {
        var type = construction.IsUserType ? "global::" + construction.Type : construction.Type;

        var arguments = construction.Arguments.Select(x =>
            x.Member is null ? Value(x.Value) : $"{Naming.ToPascalCase(x.Member)}: {Value(x.Value)}"
        );

        return $"new {type}({string.Join(", ", arguments)})";
    }

    // The properties of the class are what the members of the entity are named, and are set one by one.
    private static string Entity(EntityConstruction entity)
    {
        var members = entity.Members.Select(x =>
            $"{Naming.ToPascalCase(x.Member!)} = {Value(x.Value)}"
        );

        return $"new {entity.Type} {{ {string.Join(", ", members)} }}";
    }

    private static string Declaration(CollectionDeclaration declaration) =>
        declaration switch
        {
            KeyComparerPlan { UserType: { } type } x => KeyComparer.OfUserType(
                x.Record,
                type,
                x.Key
            ),
            KeyComparerPlan x => KeyComparer.Of(x.Record, x.Key),
            CollectionReaderPlan x => Reader(x),
            _ => throw new System.NotSupportedException($"Unknown declaration: {declaration}"),
        };

    private static string Reader(CollectionReaderPlan reader)
    {
        var (create, length, store, result) = Filling(reader);

        var writer = new SourceWriter().Open(
            $"private static {Type(reader.Type)} {MethodScope.CollectionReaderPrefix + reader.Record}({CollectionReader} rows)"
        );

        for (var i = 0; i < reader.Columns.Count; i++)
        {
            writer.Line($"var column{i} = rows.{ReadOf(reader.Columns[i])};");
        }

        writer
            .Line($"var elements = {create};")
            .Open($"for (var i = 0; i < {length}; i++)")
            .Line(store)
            .Close()
            .Line($"return {result};")
            .Close();

        return writer.ToString().TrimEnd('\n');
    }

    // The call of the collection reader that gives the column.
    private static string ReadOf(ColumnType column)
    {
        var collection = column.Collection is { } type ? ValueCollectionType.Of(type.Name) : null;

        return collection switch
        {
            null => $"ReadColumn<{column.ClrType}{(column.IsNullable ? "?" : "")}>()",
            { IsMap: true } map => $"ReadMapColumn<{map.KeyClrType}, {map.ElementClrType}>()",
            _ => $"ReadArrayColumn<{collection.ElementClrType}>()",
        };
    }

    // How the reader creates the collection, how far it fills it, how it stores an element and what it gives back.
    private static (string Create, string Length, string Store, string Result) Filling(
        CollectionReaderPlan reader
    )
    {
        var element = Type(reader.Element);
        var value = Value(reader.Value);

        if (reader.Type is MapResultType map)
        {
            // 'Add' throws on a key that is there already, so that no element is lost without a word.
            return (
                $"new {Dictionary}<{map.Key}, {element}>(column0.Length)",
                "column0.Length",
                $"elements.Add({Value(reader.Key!)}, {value});",
                "elements"
            );
        }

        var result =
            reader.Type is SetResultType
                ? $"new {KeyedSet}<{element}>(elements, {Comparer(reader, element)})"
                : "elements";

        return (
            $"new {ArrayOf(element, "column0.Length")}",
            "elements.Length",
            $"elements[i] = {value};",
            result
        );
    }

    // A member that stands alone is the key, and compares as its type does. The class that compares records is written
    // beside the reader that gives it to the set.
    private static string Comparer(CollectionReaderPlan reader, string element) =>
        reader.Comparer is { } comparer
            ? KeyComparer.InstanceOf(comparer)
            : $"{KeyComparer.EqualityComparer}<{element}>.Default";

    // The length of an array of arrays goes into the first brackets.
    private static string ArrayOf(string element, string length)
    {
        var bracket = element.IndexOf('[');

        // The '?' of an array that may be missing stands before the brackets of the array that holds it.
        return bracket < 0 || element.EndsWith("?", System.StringComparison.Ordinal)
            ? $"{element}[{length}]"
            : $"{element.Substring(0, bracket)}[{length}]{element.Substring(bracket)}";
    }
}
