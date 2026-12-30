using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Language-specific rules for lexing, recognizing top-level items, and recovering boundaries in a
/// <see cref="TokenStream"/> (090): implemented separately for <c>.goql</c> schemas and <c>.goml</c> migrations.
/// </summary>
internal interface IStatementBoundary
{
    /// <summary>Whether the lexer reads raw <c>sql { … }</c> bodies for this language (<c>.goml</c>).</summary>
    bool ReadsSqlBodies { get; }

    /// <summary>Whether an item starts at <paramref name="index"/> (for item termination and skipping).</summary>
    bool StartsItem(IReadOnlyList<Token> tokens, int index);

    /// <summary>
    /// Whether a top-level declaration or statement starts at <paramref name="index"/> (including any leading
    /// annotations allowed by the language), for recovering when an enclosing delimiter is missing.
    /// </summary>
    bool StartsStatement(IReadOnlyList<Token> tokens, int index);

    /// <summary>
    /// Checks <see cref="StartsStatement(IReadOnlyList{Token}, int)"/> and reports the first token index after any
    /// scanned non-statement prefix, preserving linear scans across multiline stretches.
    /// </summary>
    bool StartsStatement(IReadOnlyList<Token> tokens, int index, out int nextIndex);
}
