namespace Goodb.SourceGeneration.Query;

/// <summary>Names the source a reference or a collection is read from, after the path that leads to it.</summary>
internal static class SourceAlias
{
    /// <summary>
    /// The alias of <paramref name="member"/>. It is the bare name directly below the root, unless the root is called
    /// the same: inside a subquery that would hide the row the source has to be matched with. Deeper ones are joined by a
    /// dot, which no GoodbQL name can contain, so two paths never share an alias.
    /// </summary>
    public static string Of(string member, string ownerAlias, bool isRoot) =>
        isRoot && member != ownerAlias ? member : ownerAlias + "." + member;
}
