using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>The entity that a command is about.</summary>
internal static class CommandRoots
{
    /// <summary>
    /// The entity, or null when there is none of its name; one without members for a call (110), which names none.
    /// </summary>
    public static CatalogEntity? Of(CommandModel command, string module, EntityCatalog entities) =>
        command.Call is null
            ? entities.Find(command.RootEntity, module)
            : RowlessQueryPlanner.EmptyRoot(module);
}
