using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// A type as a declaration writes it: a name, or a collection of one. The type and what its collection says are one
/// thing, so that an alias carries all of it.
/// </summary>
/// <param name="Name">The type, or the type of the elements of the collection.</param>
/// <param name="Kind">The collection, or <see cref="ReferenceKind.Ref"/> for a type that is none.</param>
/// <param name="KeyType">The type of the keys of a <c>Map</c>.</param>
internal sealed record TypeReference(
    string Name,
    ReferenceKind Kind = ReferenceKind.Ref,
    string? KeyType = null
)
{
    public bool IsCollection => Kind != ReferenceKind.Ref;

    /// <summary>The size that the type says of its column (079), or null.</summary>
    public TypeSize? Size { get; init; }
}
