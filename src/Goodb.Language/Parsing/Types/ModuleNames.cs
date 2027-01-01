using System.Linq;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>One alias of a module, with what it comes to.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">
/// The type it names, through every other alias, or <see langword="null"/> for a broken alias, which is reported where
/// it is declared and nowhere that uses it.
/// </param>
/// <param name="IsEntity">Whether that type is an entity of the module.</param>
internal sealed record ModuleAlias(string Name, TypeReference? Type, bool IsEntity = false);

/// <summary>A scalar as the units of its module see it (045): a parameter of it is of its base.</summary>
/// <param name="Name">The scalar.</param>
/// <param name="Base">The value type it extends, through every alias.</param>
/// <param name="CSharp">The C# type of the user that it has, or null for one without <c>@csharp</c>.</param>
internal sealed record ModuleScalar(string Name, string Base, CSharpType? CSharp);

/// <summary>
/// What a file has to know of the other files of its module to be read (035): the aliases, which any of them declares,
/// the names that are traits, and those of traits that are refused. Equatable and without locations, so that a change
/// elsewhere reads nothing again.
/// </summary>
internal sealed record ModuleNames(
    EquatableArray<ModuleAlias> Aliases,
    EquatableArray<string> Traits,
    EquatableArray<string> RefusedTraits
)
{
    /// <summary>The module of a file that names none.</summary>
    public const string UnnamedModule = "Goodb.Generated";

    /// <summary>The names of every module of the project (049).</summary>
    public EquatableArray<string> Modules { get; init; } = new([]);

    /// <summary>
    /// The functions of the database that the module declares (042), and as <c>module.name</c> those of any module that the
    /// file writes so (049).
    /// </summary>
    public EquatableArray<string> Functions { get; init; } = new([]);

    /// <summary>
    /// The names of the entities of every module, which a parameter may be typed by (040); in the order of the names.
    /// </summary>
    public EquatableArray<string> Entities { get; init; } = new([]);

    /// <summary>The session values of the module (041).</summary>
    public EquatableArray<SessionValueModel> Sessions { get; init; } = new([]);

    /// <summary>Those and the values of every other module, which name theirs (123).</summary>
    public EquatableArray<SessionValueModel> SeenSessions { get; init; } = new([]);

    /// <summary>
    /// The scalars of the module, in the order of their names (045). Without those whose files do not agree on a base and
    /// have no C# type, and those that are refused.
    /// </summary>
    public EquatableArray<ModuleScalar> Scalars { get; init; } = new([]);

    /// <summary>
    /// The scalars whose C# type or whose base is refused where they are declared (045), which is said there and nowhere
    /// that uses them.
    /// </summary>
    public EquatableArray<string> RefusedScalars { get; init; } = new([]);

    /// <summary>
    /// Those of <see cref="RefusedScalars"/> that the files of the module declare with different bases (131). What has
    /// one is not judged, so that nothing but the declarations is said to be wrong.
    /// </summary>
    public EquatableArray<string> DisputedScalars { get; init; } = new([]);

    /// <summary>
    /// The names of scalars and aliases that several other modules declare, written where the module of the file declares
    /// none (049).
    /// </summary>
    public EquatableArray<ImportedAmbiguity> AmbiguousTypes { get; init; } = new([]);

    /// <summary>The names of the <c>record</c> declarations of the module (048).</summary>
    public EquatableArray<string> Records { get; init; } = new([]);

    /// <summary>
    /// The records of every file of the module as they are declared (055), which a collection with a table of another
    /// file is of. They carry their places, for what is wrong with them there, so that a change of the lines of a
    /// record reads the files of its module again.
    /// </summary>
    public EquatableArray<RecordModel> RecordModels { get; init; } = new([]);

    public static ModuleNames None { get; } =
        new(
            new EquatableArray<ModuleAlias>([]),
            new EquatableArray<string>([]),
            new EquatableArray<string>([])
        );

    /// <summary>The scalar of that name, or null for what is none.</summary>
    public ModuleScalar? ScalarNamed(string? name) => Scalars.FirstOrDefault(x => x.Name == name);

    /// <summary>The C# type of the user that a scalar names (045), or null for one without, and for no scalar.</summary>
    public CSharpType? CSharpOf(string? scalar) => ScalarNamed(scalar)?.CSharp;

    /// <summary>What a written type name means among the aliases.</summary>
    public AliasMeaning Resolve(string written) =>
        Aliases.FirstOrDefault(x => x.Name == written) switch
        {
            null => new AliasMeaning.None(),
            { Type: null } => new AliasMeaning.Broken(),
            { Type: { IsCollection: true } collection } => new AliasMeaning.OfCollection(
                written,
                collection
            ),
            { Type: { } type, IsEntity: var isEntity } => new AliasMeaning.OfType(
                written,
                type.Name,
                isEntity
            )
            {
                Size = type.Size,
            },
        };
}
