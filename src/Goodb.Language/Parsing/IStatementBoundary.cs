using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Language-specific rules for recognizing top-level items and recovery boundaries in a <see cref="TokenStream"/>
/// (090): implemented separately for <c>.goql</c> schemas and <c>.goml</c> migrations.
/// </summary>
internal interface IStatementBoundary
{
    /// <summary>Whether an item starts at <paramref name="index"/> (for item termination and skipping).</summary>
    bool StartsItem(IReadOnlyList<Token> tokens, int index);

    /// <summary>
    /// Whether a top-level declaration or statement starts at <paramref name="index"/> (including any leading
    /// annotations allowed by the language), for recovering when an enclosing delimiter is missing.
    /// </summary>
    bool StartsStatement(IReadOnlyList<Token> tokens, int index);
}
