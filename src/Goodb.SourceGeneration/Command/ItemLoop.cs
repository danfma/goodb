using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The loop of a generated method over the items of a list (055). It goes by position, so that no enumerator is
/// allocated.
/// </summary>
internal static class ItemLoop
{
    /// <summary>The local that holds the item.</summary>
    public const string Item = MethodScope.ReservedPrefix + "item";

    /// <summary>The local that holds its position.</summary>
    public const string Position = MethodScope.ReservedPrefix + "at";

    /// <summary>Opens the loop, which the writer closes, over the list that a parameter holds.</summary>
    public static void Open(SourceWriter writer, string parameter)
    {
        var list = MethodScope.Identifier(parameter);

        writer.Open($"for (var {Position} = 0; {Position} < {list}.Count; {Position}++)");
        writer.Line($"var {Item} = {list}[{Position}];");
    }
}
