using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Top-level declaration boundaries and module-name rules for <c>.goql</c> schema and unit files (090).</summary>
internal sealed class SchemaStatementBoundary : IStatementBoundary
{
    private SchemaStatementBoundary() { }

    public static SchemaStatementBoundary Instance { get; } = new();

    /// <inheritdoc />
    public bool StartsItem(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Kind == TokenKind.Parameter
        || StartsDeclarationWithoutAnnotations(tokens, index);

    /// <inheritdoc />
    public bool StartsStatement(IReadOnlyList<Token> tokens, int index)
    {
        if (StartsDeclarationWithoutAnnotations(tokens, index))
        {
            return true;
        }

        if (!AnnotationReader.StartsAnnotation(tokens[index]))
        {
            return false;
        }

        var at = index;

        while (at < tokens.Count && AnnotationReader.StartsAnnotation(tokens[at]))
        {
            at++;

            if (at + 1 < tokens.Count && tokens[at].Kind == TokenKind.DoubleColon)
            {
                at += 2;
            }

            if (at < tokens.Count && tokens[at].Kind == TokenKind.LeftParen)
            {
                var depth = 1;
                at++;

                while (at < tokens.Count && depth > 0 && tokens[at].Kind != TokenKind.EndOfFile)
                {
                    if (tokens[at].Kind == TokenKind.LeftParen)
                    {
                        depth++;
                    }
                    else if (tokens[at].Kind == TokenKind.RightParen)
                    {
                        depth--;
                    }

                    at++;
                }
            }
        }

        return at < tokens.Count && StartsDeclarationWithoutAnnotations(tokens, at);
    }

    /// <summary>
    /// Whether the token at <paramref name="index"/> can be read as the name after <c>module</c>, rather than the
    /// start of a declaration following an unfinished <c>module</c> (090).
    /// </summary>
    public static bool StartsModuleName(IReadOnlyList<Token> tokens, int index)
    {
        var current = tokens[index];

        if (current.Kind != TokenKind.Identifier)
        {
            return false;
        }

        var startsNewLine = index > 0 && ItemEnd.IsNewLine(tokens[index - 1], current);
        var peek = tokens[System.Math.Min(index + 1, tokens.Count - 1)];

        return !(
            StartsDeclarationWithoutAnnotations(tokens, index)
            && (startsNewLine || !ItemEnd.IsNewLine(current, peek))
        );
    }

    private static bool StartsDeclarationWithoutAnnotations(IReadOnlyList<Token> tokens, int index)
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
