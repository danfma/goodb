namespace Goodb.SourceGeneration.Query;

/// <summary>Names the source a reference or a collection is read from, after the path that leads to it.</summary>
internal static class SourceAlias
{
    /// <summary>
    /// The alias of <paramref name="member"/>. It is the bare name directly below the root, unless the root is called
    /// the same: inside a subquery that would hide the row the source has to be matched with. Deeper ones are joined by a
    /// dot, which no GoodbQL name can contain. Two paths share an alias only below the row of a <c>join</c> that both lead
    /// to (120), and only where the source is joined in the same way for both.
    /// </summary>
    public static string Of(string member, string ownerAlias, bool isRoot) =>
        isRoot && member != ownerAlias ? member : ownerAlias + "." + member;

    /// <summary>
    /// The alias of <paramref name="member"/> for an optional path that leads to the row of an inner <c>join</c>. It is a
    /// <c>LEFT JOIN</c> there, and an <c>INNER JOIN</c> under <see cref="Of"/> for what begins at the name of that row: the
    /// question mark, which no name can contain either, keeps the two apart (120).
    /// </summary>
    public static string OfOptionalPath(string member, string ownerAlias) =>
        ownerAlias + "?." + member;
}
