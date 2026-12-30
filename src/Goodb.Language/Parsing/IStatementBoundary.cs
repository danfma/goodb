using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Language-specific rules for recognizing top-level items and recovery boundaries in a <see cref="TokenStream"/>
/// (090): implemented separately for <c>.goql</c> schemas and <c>.goml</c> migrations.
/// </summary>
internal interface IStatementBoundary
{
    /// <summary>
    /// Whether top-level declarations in this language may be preceded by <c>@annotation</c>s (true for <c>.goql</c>,
    /// false for <c>.goml</c>).
    /// </summary>
    bool AllowsLeadingAnnotations { get; }

    /// <summary>Whether an item starts at <paramref name="index"/> (for item termination and skipping).</summary>
    bool StartsItem(IReadOnlyList<Token> tokens, int index);

    /// <summary>
    /// Whether a top-level declaration or statement without leading annotations starts at <paramref name="index"/>
    /// (for recovering across lines when an enclosing delimiter is missing).
    /// </summary>
    bool StartsStatement(IReadOnlyList<Token> tokens, int index);
}
