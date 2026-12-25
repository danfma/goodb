using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>One <c>name: value</c> in parentheses after a type, as written (034).</summary>
/// <param name="Name">The name of the option.</param>
/// <param name="Values">Its value, or those in brackets.</param>
/// <param name="IsBracketed">Whether brackets stand around them.</param>
/// <param name="Location">Where the name stands.</param>
internal sealed record WrittenOption(
    string Name,
    IReadOnlyList<WrittenValue> Values,
    bool IsBracketed,
    LocationInfo Location
)
{
    /// <summary>The option as it is written again, in a message that shows a declaration.</summary>
    public override string ToString() =>
        IsBracketed ? $"{Name}: [{string.Join(", ", Values)}]" : $"{Name}: {Values[0]}";
}

/// <summary>A value of an option, as written.</summary>
/// <param name="Text">The identifier, the number or the content of the text.</param>
/// <param name="Kind">The kind of token the value is.</param>
/// <param name="IsDescending">Whether <c>desc</c> follows it.</param>
internal sealed record WrittenValue(string Text, TokenKind Kind, bool IsDescending)
{
    public bool IsName => Kind == TokenKind.Identifier;

    public override string ToString() =>
        (Kind == TokenKind.String ? $"\"{Text}\"" : Text) + (IsDescending ? " desc" : string.Empty);
}
