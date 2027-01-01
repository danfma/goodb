using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.TypeExtensions;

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
        tokens[index].Kind == TokenKind.Parameter
        || StartsDeclarationWithoutAnnotations(tokens, index);

    /// <inheritdoc />
    public bool StartsStatement(IReadOnlyList<Token> tokens, int index, out int nextIndex)
    {
        if (StartsDeclarationWithoutAnnotations(tokens, index))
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

        return at < tokens.Count && StartsDeclarationWithoutAnnotations(tokens, at);
    }

    /// <summary>
    /// Whether the token at <paramref name="index"/> can be read as the name after <c>module</c>, rather than the
    /// start of a declaration following an unfinished <c>module</c> (090).
    /// </summary>
    public static bool StartsModuleName(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Kind == TokenKind.Identifier
        && !StartsDeclarationWithoutAnnotations(tokens, index);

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
                    || StartsDeclarationWithoutAnnotations(tokens, at)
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

    private static bool StartsDeclarationWithoutAnnotations(IReadOnlyList<Token> tokens, int index)
    {
        Token At(int offset) => tokens[System.Math.Min(index + offset, tokens.Count - 1)];

        var first = At(0);
        var second = At(1);
        var third = At(2);

        if (ItemEnd.IsNewLine(first, second))
        {
            return false;
        }

        return ExtensionWord.Starts(first, second, third)
            || TypeExtensionSyntax.Starts(first, second, third)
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
                            or "view"
                            or "alias"
                            or "function"
                            or "session"
                            or "query"
                            or "mutation"
                            or "group"
                            or "module"
                    || RecordWord.Is(first.Text)
                    || (first.Text == "stream" && second.Text is "query" or "mutation")
                )
            );
    }
}
