using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a schema declares that has a C# type of its name.</summary>
internal enum DeclaredTypeKind
{
    Entity,
    Record,
}

/// <summary>An entity or a <c>record</c> of a file whose C# type is not generated.</summary>
internal sealed record WithheldType(DeclaredTypeKind Kind, string SchemaPath, string Name);

/// <summary>
/// What is not generated because its name in C# is taken (#251). Each name is told by its own rule; generated all the
/// same, it would add errors of C# in code that nobody wrote.
/// </summary>
/// <param name="Types">
/// The entities and records. The keys of such an entity are still generated, as the entities that refer to it hold them.
/// </param>
/// <param name="Units">Where each query and mutation is named.</param>
/// <param name="Keys">The types of keys, and the class of their extensions.</param>
internal sealed record WithheldDeclarations(
    EquatableArray<WithheldType> Types,
    EquatableArray<LocationInfo> Units,
    EquatableArray<ClashingKey> Keys
)
{
    public static WithheldDeclarations None { get; } = new([], [], []);

    public bool Holds(DeclaredTypeKind kind, SchemaModel schema, string name) =>
        Types.Contains(new WithheldType(kind, schema.FilePath, name));

    /// <summary>Whether the unit that is named there is one of them.</summary>
    public bool HoldsUnit(LocationInfo? name) => name is not null && Units.Contains(name);
}
