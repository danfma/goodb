using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The entities that a reference may reach, with the types of their keys, which type the columns that refer to them.
/// Built once for all the tables whose references reach the same entities.
/// </summary>
internal sealed class ReferenceTargets
{
    private ReferenceTargets(IReadOnlyList<EntityModel> entities)
    {
        Entities = entities;
        KeyTypes = EntityColumns.KeyTypes(entities);
    }

    public IReadOnlyList<EntityModel> Entities { get; }

    /// <summary>The type of the key of each entity that has one, by its name.</summary>
    public IReadOnlyDictionary<string, string> KeyTypes { get; }

    public static ReferenceTargets Of(IReadOnlyList<EntityModel> entities) => new(entities);
}
