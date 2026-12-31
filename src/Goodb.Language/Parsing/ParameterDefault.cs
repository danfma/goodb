using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What a parameter of a query is when the caller leaves it out (100).</summary>
/// <param name="Literal">The literal, or null for <c>null</c>.</param>
/// <param name="Written">The value as the declaration writes it.</param>
internal sealed record ParameterDefault(LiteralExpression? Literal, string Written)
{
    public const string NullWord = "null";

    /// <summary>The value <c>null</c>.</summary>
    public static ParameterDefault Null { get; } = new(Literal: null, NullWord);

    /// <summary>
    /// One that was reported, or one still being written at the cursor of a type that takes no <c>null</c>. It keeps the
    /// place of a default, so that nothing is said of the order.
    /// </summary>
    public static ParameterDefault Refused { get; } = new(Literal: null, string.Empty);

    public bool IsNull => Literal is null && !IsRefused;

    public bool IsRefused => Written.Length == 0;

    /// <summary>Whether it is a number under zero.</summary>
    public bool IsNegative =>
        Literal is { Kind: LiteralKind.Number, Text: var number }
        && number.StartsWith("-", System.StringComparison.Ordinal)
        && number.Any(x => x is >= '1' and <= '9');
}
