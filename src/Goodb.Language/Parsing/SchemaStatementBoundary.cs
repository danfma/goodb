using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Top-level declaration boundaries for <c>.goql</c> schema and unit files (090).</summary>
internal sealed class SchemaStatementBoundary : IStatementBoundary
{
    private SchemaStatementBoundary() { }

    public static SchemaStatementBoundary Instance { get; } = new();

    /// <inheritdoc />
    public bool AllowsLeadingAnnotations => true;

    /// <inheritdoc />
    public bool StartsItem(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Kind == TokenKind.Parameter || StartsStatement(tokens, index);

    /// <inheritdoc />
    public bool StartsStatement(IReadOnlyList<Token> tokens, int index)
    {
        Token At(int offset) => tokens[System.Math.Min(index + offset, tokens.Count - 1)];

        var first = At(0);
        var second = At(1);
        var third = At(2);

        return ExtensionWord.Starts(first, second, third)
            || (
                first.Kind == TokenKind.Identifier
                && second.Kind == TokenKind.Identifier
                && (
                    first.Text
                        is "entity"
                            or "abstract"
                            or "external"
                            or "scalar"
                            or "trait"
                            or "alias"
                            or "function"
                            or "session"
                            or "record"
                            or "struct"
                            or "query"
                            or "mutation"
                            or "group"
                            or "module"
                    || (first.Text == "stream" && second.Text is "query" or "mutation")
                )
            );
    }
}
