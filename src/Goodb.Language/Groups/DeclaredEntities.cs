using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Groups;

/// <summary>A concrete entity one file declares.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Location">Where it is named; null where the rules that read it need the name alone.</param>
internal sealed record DeclaredEntity(string Name, LocationInfo? Location);

/// <summary>The entity types one file declares: all that the rules of groups need of a schema.</summary>
/// <param name="ModuleName">The declared module.</param>
/// <param name="FilePath">The file.</param>
/// <param name="Entities">The concrete entities; an abstract one emits no type.</param>
internal sealed record DeclaredEntities(
    string ModuleName,
    string FilePath,
    EquatableArray<DeclaredEntity> Entities
)
{
    /// <summary>The records (048), each of which emits a type as an entity does.</summary>
    public EquatableArray<DeclaredEntity> Records { get; init; } = new([]);

    /// <summary>The record of the values of the session of its module, which emits a type too; null without one.</summary>
    public SessionRecord? SessionRecord { get; init; }

    public IEnumerable<string> Names => Entities.Select(x => x.Name);

    /// <summary>
    /// The entities by name, so that an edit that only moves declarations changes nothing of them: what code is
    /// written from.
    /// </summary>
    public static DeclaredEntities Of(SchemaModel schema) => Of(schema, x => null, isPlaced: false);

    /// <summary>The entities with where each is named: what a diagnostic about one is reported with.</summary>
    public static DeclaredEntities Placed(SchemaModel schema) =>
        Of(schema, x => x.NameLocation, isPlaced: true);

    private static DeclaredEntities Of(
        SchemaModel schema,
        System.Func<EntityModel, LocationInfo?> location,
        bool isPlaced
    ) =>
        new(
            schema.ModuleName,
            schema.FilePath,
            new EquatableArray<DeclaredEntity>(
                schema
                    .Entities.Where(x => !x.IsTemplate)
                    .Concat(schema.Views)
                    .Select(x => new DeclaredEntity(x.Name, location(x)))
                    .ToArray()
            )
        )
        {
            Records = new EquatableArray<DeclaredEntity>(
                schema
                    .Records.Select(x => new DeclaredEntity(x.Name, isPlaced ? x.Location : null))
                    .ToArray()
            ),
            SessionRecord = SessionRecord.Of(schema),
        };
}
