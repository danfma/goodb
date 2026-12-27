using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A scalar of another file, under the name that the file writes it by.</summary>
internal sealed record ImportedScalar(string Written, ScalarTypeModel Scalar);

/// <summary>What another file declares that the file extends, under the name that it writes it by.</summary>
internal sealed record ImportedEntity(string Written, EntityModel Entity);

/// <summary>
/// A name that the file writes and that does not say which declaration it means: several modules declare it, none of
/// them the file's, or the files of one declare it differently.
/// </summary>
internal sealed record ImportedAmbiguity(string Written, EquatableArray<string> Modules)
{
    /// <summary>
    /// Whether a member of the type is refused for it. An entity that the files of one module declare differently is
    /// told of where it is declared.
    /// </summary>
    public bool RefusesMembers { get; init; } = true;
}

/// <summary>
/// What the parser of one file takes from the other files of the project (049): their scalars, and the declarations that
/// it may extend. Equatable, so that a file is read again only when what it takes changes.
/// </summary>
internal sealed record FileImports(
    EquatableArray<ImportedScalar> Scalars,
    EquatableArray<ImportedEntity> Entities,
    EquatableArray<ImportedAmbiguity> Ambiguous,
    EquatableArray<string> Circular
)
{
    public static FileImports None { get; } =
        new(
            new EquatableArray<ImportedScalar>([]),
            new EquatableArray<ImportedEntity>([]),
            new EquatableArray<ImportedAmbiguity>([]),
            new EquatableArray<string>([])
        );
}
