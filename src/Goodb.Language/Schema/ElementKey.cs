using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What tells the elements of a <c>Set</c> apart (034).</summary>
internal static class ElementKey
{
    /// <summary>
    /// The member of <paramref name="element"/> that <c>key:</c> names, or else the members of its primary key, which may
    /// be none.
    /// </summary>
    public static IReadOnlyList<string> Of(ReferenceModel set, EntityModel element) =>
        set.Key is { } named ? [named.Member] : EntityColumns.KeyMemberNames(element);
}
