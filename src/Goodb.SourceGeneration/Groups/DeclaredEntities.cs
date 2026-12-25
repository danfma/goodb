using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// The entity types one file declares, by name: all that the rules of groups need of a schema, so that an edit that
/// only moves declarations reruns none of them.
/// </summary>
/// <param name="ModuleName">The declared module.</param>
/// <param name="FilePath">The file.</param>
/// <param name="Names">The concrete entities; an abstract one emits no type.</param>
internal sealed record DeclaredEntities(
    string ModuleName,
    string FilePath,
    EquatableArray<string> Names
)
{
    public static DeclaredEntities Of(SchemaModel schema) =>
        new(
            schema.ModuleName,
            schema.FilePath,
            new EquatableArray<string>(
                schema.Entities.Where(x => !x.IsTemplate).Select(x => x.Name).ToArray()
            )
        );
}
