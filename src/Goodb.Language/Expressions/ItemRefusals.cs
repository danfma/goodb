using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>What is said of a <c>[key]</c> that reads nothing (047).</summary>
internal static class ItemRefusals
{
    public const string NotAMap = "only a Map has items, which '[key]' reads";

    public static string NotOfAMap(ReferenceKind kind) =>
        kind == ReferenceKind.List
            ? "'list[n]' does not exist: with holes in the numbers of a List, 'n' would be now the position and now the index"
            : $"a {kind} has no keys; only a Map has items, which '[key]' reads";
}
