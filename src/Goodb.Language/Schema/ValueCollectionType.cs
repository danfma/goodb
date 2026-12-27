using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The type of a member that is a collection of values, which is one column of its owner (037). It is written as the
/// type of the column, <c>Set&lt;String&gt;</c> or <c>Map&lt;String, Int&gt;</c>, which is how a property, a column, a
/// parameter and a snapshot name it.
/// </summary>
/// <param name="Kind">Which collection.</param>
/// <param name="Element">The type of the elements, or of the values of a <c>Map</c>.</param>
/// <param name="Key">The type of the keys of a <c>Map</c>; null for the other kinds.</param>
internal sealed record ValueCollectionType(ReferenceKind Kind, string Element, string? Key)
{
    private const string ReadOnly = "global::System.Collections.Generic.IReadOnly";

    /// <summary>The types that both databases keep in a collection without loss.</summary>
    public static readonly IReadOnlyList<string> ElementTypes =
    [
        "String",
        "Char",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Decimal",
        "Bool",
        "Uuid",
        "DateTime",
        "LocalDateTime",
        "Date",
        "Time",
    ];

    /// <summary>
    /// Those a key of a <c>Map</c> can be. Not <c>Decimal</c>: <c>1.5</c> and <c>1.50</c> are one key in C# and two in
    /// JSON.
    /// </summary>
    public static readonly IReadOnlyList<string> KeyTypes =
    [
        .. ElementTypes.Where(x => x != "Decimal"),
    ];

    public bool IsMap => Kind == ReferenceKind.Map;

    public bool IsSet => Kind == ReferenceKind.Set;

    /// <summary>The type as a column names it.</summary>
    public string Name => IsMap ? $"Map<{Key}, {Element}>" : $"{Kind}<{Element}>";

    /// <summary>The C# type of the element.</summary>
    public string ElementClrType => ClrTypeOf(Element);

    /// <summary>The C# type of a key of a <c>Map</c>.</summary>
    public string KeyClrType => ClrTypeOf(Key!);

    /// <summary>The C# type of the collection.</summary>
    public string ClrType =>
        Kind switch
        {
            ReferenceKind.Set => $"{ReadOnly}Set<{ElementClrType}>",
            ReferenceKind.Map => $"{ReadOnly}Dictionary<{KeyClrType}, {ElementClrType}>",
            _ => $"{ReadOnly}List<{ElementClrType}>",
        };

    /// <summary>
    /// The collection that <paramref name="dslType"/> names, or null when it is the type of one value or a collection of
    /// what none can hold.
    /// </summary>
    public static ValueCollectionType? Of(string dslType) =>
        Read(dslType) is { } type && type.HoldsWhatItCan() ? type : null;

    /// <summary>The collection of values that a type as written is, or null when it is none.</summary>
    public static ValueCollectionType? Of(TypeReference written) =>
        Of(
            written.KeyType is null
                ? $"{written.Kind}<{written.Name}>"
                : $"{written.Kind}<{written.KeyType}, {written.Name}>"
        );

    /// <summary>
    /// The storage of a member that is known by the name of its type alone, as one that a migration froze or names is:
    /// only a column has a type that says it is a collection.
    /// </summary>
    public static CollectionStorage? StorageOfColumnType(string dslType) =>
        Of(dslType) is null ? null : CollectionStorage.Column;

    private bool HoldsWhatItCan() =>
        ElementTypes.Contains(Element) && (Key is null || KeyTypes.Contains(Key));

    private static ValueCollectionType? Read(string dslType)
    {
        var open = dslType.IndexOf('<');

        if (open <= 0 || dslType[dslType.Length - 1] != '>')
        {
            return null;
        }

        var inside = dslType
            .Substring(open + 1, dslType.Length - open - 2)
            .Split(',')
            .Select(x => x.Trim())
            .ToArray();

        return dslType.Substring(0, open) switch
        {
            "Set" when inside.Length == 1 => new(ReferenceKind.Set, inside[0], null),
            "List" when inside.Length == 1 => new(ReferenceKind.List, inside[0], null),
            "Bag" when inside.Length == 1 => new(ReferenceKind.Bag, inside[0], null),
            "Map" when inside.Length == 2 => new(ReferenceKind.Map, inside[1], inside[0]),
            _ => null,
        };
    }

    private static string ClrTypeOf(string dslType) =>
        TypeMap.TryMap(dslType, out var clrType)
            ? clrType
            : throw new System.InvalidOperationException($"No C# type for {dslType}.");
}
