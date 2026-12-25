using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>One argument of an annotation, as written.</summary>
/// <param name="Name">The name before <c>:</c>, or <see langword="null"/> for a positional one.</param>
/// <param name="Value">The text of a string without its quotes, or the number or identifier.</param>
/// <param name="Kind">The kind of token the value is.</param>
internal sealed record AnnotationArgument(string? Name, string Value, TokenKind Kind);

/// <summary><c>@name</c> or <c>@name(arguments)</c> as written, before anything says whether it may stand where it is.</summary>
/// <param name="Name">The name after <c>@</c>.</param>
/// <param name="Arguments">Positional and named arguments, in order.</param>
/// <param name="Expression">The tokens of the expression of <c>@check</c>.</param>
/// <param name="Text">The annotation as written.</param>
/// <param name="Location">Where its name stands.</param>
internal sealed record Annotation(
    string Name,
    EquatableArray<AnnotationArgument> Arguments,
    EquatableArray<CheckToken> Expression,
    string Text,
    LocationInfo Location
);
