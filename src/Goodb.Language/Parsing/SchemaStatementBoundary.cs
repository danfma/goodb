using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Top-level declaration boundaries and module-name rules for <c>.goql</c> schema and unit files (090).</summary>
internal sealed class SchemaStatementBoundary : IStatementBoundary
{
    private SchemaStatementBoundary() { }

    public static SchemaStatementBoundary Instance { get; } = new();

    /// <inheritdoc />
    public bool ReadsSqlBodies => false;

    /// <inheritdoc />
    public bool StartsItem(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Kind == TokenKind.Parameter || DeclarationWords.Starts(tokens, index);

    /// <inheritdoc />
    public bool StartsStatement(IReadOnlyList<Token> tokens, int index, out int nextIndex)
    {
        if (DeclarationWords.Starts(tokens, index))
        {
            nextIndex = index;

            return true;
        }

        if (!AnnotationReader.StartsAnnotation(tokens[index]))
        {
            nextIndex = index + 1;

            return false;
        }

        var at = index;

        while (at < tokens.Count && AnnotationReader.StartsAnnotation(tokens[at]))
        {
            if (!TrySkipAnnotation(tokens, ref at))
            {
                nextIndex = at;

                return false;
            }
        }

        nextIndex = at;

        return at < tokens.Count && DeclarationWords.Starts(tokens, at);
    }

    /// <summary>
    /// Whether the token at <paramref name="index"/> can be read as the name after <c>module</c>, rather than the
    /// start of a declaration following an unfinished <c>module</c> (090).
    /// </summary>
    public static bool StartsModuleName(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Kind == TokenKind.Identifier && !DeclarationWords.Starts(tokens, index);

    private static bool TrySkipAnnotation(IReadOnlyList<Token> tokens, ref int at)
    {
        at++;

        if (at < tokens.Count && tokens[at].Kind == TokenKind.DoubleColon)
        {
            at++;

            if (
                at >= tokens.Count
                || tokens[at].Kind != TokenKind.Identifier
                || ItemEnd.IsNewLine(tokens[at - 1], tokens[at])
            )
            {
                return false;
            }

            at++;
        }

        if (at >= tokens.Count || tokens[at].Kind != TokenKind.LeftParen)
        {
            return true;
        }

        var depth = 1;
        at++;

        while (at < tokens.Count && depth > 0)
        {
            var kind = tokens[at].Kind;

            if (
                kind
                is TokenKind.Semicolon
                    or TokenKind.LeftBrace
                    or TokenKind.RightBrace
                    or TokenKind.EndOfFile
            )
            {
                return false;
            }

            if (
                ItemEnd.IsNewLine(tokens[at - 1], tokens[at])
                && (
                    AnnotationReader.StartsAnnotation(tokens[at])
                    || DeclarationWords.Starts(tokens, at)
                )
            )
            {
                return false;
            }

            if (kind == TokenKind.LeftParen)
            {
                depth++;
            }
            else if (kind == TokenKind.RightParen)
            {
                depth--;
            }

            at++;
        }

        return depth == 0;
    }
}
