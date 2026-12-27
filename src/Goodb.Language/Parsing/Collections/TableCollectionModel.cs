using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>Where a collection is stored: the one thing that tells the three kinds of collection apart (048).</summary>
internal enum CollectionStorage
{
    /// <summary>A column of its owner (037).</summary>
    Column,

    /// <summary>A table of its own, which the collection declares (048).</summary>
    Table,

    /// <summary>The table of the entity of its elements (030).</summary>
    Entity,
}

/// <summary>The names that a collection with a table gives, each in quotes (048 FR-002).</summary>
/// <param name="Name">The table.</param>
/// <param name="Schema">Its database schema, or none: then it is that of the module.</param>
/// <param name="Owner">The column of the key of the owner, or none.</param>
/// <param name="Key">The column of the key of a <c>Map</c>, or none.</param>
/// <param name="Index">The column of the position of a <c>List</c>, or none.</param>
/// <param name="Value">The column of a value, or none.</param>
/// <param name="Location">Where <c>table:</c> stands.</param>
internal sealed record CollectionTableNames(
    string Name,
    string? Schema,
    string? Owner,
    string? Key,
    string? Index,
    string? Value,
    LocationInfo Location
);

/// <summary>The members of an item of a collection that is more than one value (048 FR-009).</summary>
/// <param name="Name">The name of the <c>struct</c>.</param>
/// <param name="Members">Its value members, in source order.</param>
/// <param name="Location">Where it is named.</param>
internal sealed record StructModel(
    string Name,
    EquatableArray<PropertyModel> Members,
    LocationInfo Location
)
{
    /// <summary>
    /// The module that declares it: an entity of another module has it where it extends an abstract entity (049).
    /// </summary>
    public string Module { get; init; } = string.Empty;
}

/// <summary>A collection of values, or of a <c>struct</c>, with a table of its own (048).</summary>
/// <param name="Name">The name of the member.</param>
/// <param name="Kind">Which collection.</param>
/// <param name="Element">The value type of the elements, or the name of their <c>struct</c>.</param>
/// <param name="KeyType">The value type of the keys of a <c>Map</c>; null for the other kinds.</param>
/// <param name="Table">The names in the database.</param>
/// <param name="NameLocation">Where the member is named.</param>
/// <param name="ElementLocation">Where the element is written.</param>
internal sealed record TableCollectionModel(
    string Name,
    ReferenceKind Kind,
    string Element,
    string? KeyType,
    CollectionTableNames Table,
    LocationInfo NameLocation,
    LocationInfo ElementLocation
)
{
    /// <summary>The <c>struct</c> of the elements, or null where they are values.</summary>
    public StructModel? Struct { get; init; }

    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>
    /// What tells its table from every other one through every rename, in the replay of migrations; zero elsewhere.
    /// </summary>
    public int Serial { get; init; }
}
