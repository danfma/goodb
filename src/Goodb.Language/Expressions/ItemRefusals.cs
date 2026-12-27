using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>What is said of a <c>[key]</c> that reads nothing (047).</summary>
internal static class ItemRefusals
{
    public const string NotAMap = "only a Map has items, which '[key]' reads";

    /// <summary>A map that a shape names without the row it is a member of, and what to write for it.</summary>
    /// <param name="map">The map.</param>
    /// <param name="entity">The entity of the shape.</param>
    /// <param name="row">How the row of the shape is written, or null.</param>
    /// <param name="collection">The collection that the row is an element of, or null.</param>
    public static string WithoutItsRow(string map, string entity, string? row, string? collection)
    {
        var said = $"'{map}' is a member of '{entity}', which is read through its row";
        var lower = entity.ToLowerInvariant();

        // The row of the query may have the name of the entity, as in a collection of an entity inside itself.
        var name =
            collection?.StartsWith(lower + ".", System.StringComparison.Ordinal) == true
                ? "each_" + lower
                : lower;

        return row is not null ? $"{said}: write '{row}.{map}[key]'"
            : collection is not null
                ? $"{said}, and a nested shape names none of its elements: select them with a query in "
                    + $"parentheses, '= (from {name} in {collection} select {name} {{ … }})', and write "
                    + $"'{name}.{map}[key]' in it"
            : $"{said}, and this shape has no name for one";
    }

    public static string NotOfAMap(ReferenceKind kind) =>
        kind == ReferenceKind.List
            ? "'list[n]' does not exist: with holes in the numbers of a List, 'n' would be now the position and now the index"
            : $"a {kind} has no keys; only a Map has items, which '[key]' reads";
}
