using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What can stand alone for the elements of a collection (034): a value member, or the id of a reference.</summary>
internal static class SingleMemberRules
{
    /// <summary>
    /// Why <paramref name="path"/> cannot, or <see langword="null"/>. Its first name has to be a member of
    /// <paramref name="element"/>.
    /// </summary>
    public static string? Refusal(
        ReferenceModel collection,
        CatalogEntity element,
        EquatableArray<string> path,
        EntityCatalog entities
    )
    {
        var name = path[0];
        var reference = element.Model.References.FirstOrDefault(x => x.Name == name);

        var shapeProblem = reference is null
            ? ValueProblem(path)
            : ReferenceProblem(element, reference, path, entities);

        if (shapeProblem is not null || collection.Kind != ReferenceKind.Set)
        {
            return shapeProblem;
        }

        var key = ElementKey.Of(collection, element.Model);

        return key.Count == 1 && key[0] == name
            ? null
            : "a Set takes alone only the member that is its whole key; select members in braces, or declare the collection a Bag";
    }

    private static string? ValueProblem(EquatableArray<string> path) =>
        path.Count == 1 ? null : $"'{path[0]}' has no members";

    private static string? ReferenceProblem(
        CatalogEntity element,
        ReferenceModel reference,
        EquatableArray<string> path,
        EntityCatalog entities
    )
    {
        if (reference.Kind != ReferenceKind.Ref)
        {
            return $"'{reference.Name}' is a collection";
        }

        var target = entities.Target(element, reference);

        if (target is { HasCompositeKey: true })
        {
            return $"'{reference.Name}' is held by several columns; select its members in braces";
        }

        // A target without a key is reported with the schema.
        var id = target is null ? null : EntityColumns.SingleKey(target.Model)?.Name;

        if (path.Count == 1)
        {
            return $"'{reference.Name}' is an object; select its id, as '{reference.Name}.{id ?? "id"}'";
        }

        return path.Count == 2 && path[1] == id
            ? null
            : $"only the id of '{reference.Name}' can be taken, as '{reference.Name}.{id ?? "id"}'";
    }
}
