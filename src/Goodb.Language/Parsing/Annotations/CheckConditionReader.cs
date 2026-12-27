using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// The condition that stands first in the parentheses of a <c>check</c> or of a policy: GoodbQL, and for a
/// <c>check</c> also SQL (061), which <c>language:</c> says, wherever it is written after the condition.
/// </summary>
internal static class CheckConditionReader
{
    private const string Check = "check";

    /// <summary>Reads the condition, or reports why it cannot be read.</summary>
    public static WrittenCondition Read(TokenStream tokens, string annotation)
    {
        var isCheck = annotation == Check;
        var written = isCheck ? LanguageWritten(tokens) : null;

        if (written is { } language && !IsLanguage(language))
        {
            tokens.Report(
                DiagnosticDescriptors.UnknownCheckLanguage,
                tokens.LocationOf(language),
                language.Text
            );

            return WrittenCondition.Unread;
        }

        var isSql = written is { Text: CheckLanguage.Sql };

        if (isCheck && TryReadText(tokens) is { } text)
        {
            return WrittenCondition.InQuotes(text, isSql, written is not null);
        }

        // Before the condition is read, since SQL without quotes does not read as GoodbQL.
        if (isSql)
        {
            tokens.Report(
                DiagnosticDescriptors.SqlCheckWithoutText,
                tokens.LocationOf(written!.Value)
            );

            return WrittenCondition.Unread;
        }

        return ReadExpression(tokens, annotation);
    }

    /// <summary>The annotation with what its condition in quotes says.</summary>
    public static Annotation WithText(
        TokenStream tokens,
        Annotation annotation,
        Token text,
        WrittenCondition condition
    )
    {
        if (condition.IsSql)
        {
            return annotation with { Sql = TextLiteral.DecodeSchema(text.Text) };
        }

        var expression = tokens.ReadCheckInText(
            text,
            $"'@{annotation.Name}'",
            condition.IsLanguageWritten ? null : CheckLanguage.SqlNote
        );

        return annotation with
        {
            Check = expression,
            IsMalformed = expression is null,
        };
    }

    private static bool IsLanguage(Token written) =>
        written is { Kind: TokenKind.String, Text: CheckLanguage.Goql or CheckLanguage.Sql };

    // The value of 'language:' inside the parentheses that start here, if it is written.
    private static Token? LanguageWritten(TokenStream tokens)
    {
        var depth = 0;

        for (var i = 0; ; i++)
        {
            var token = tokens.PeekAt(i);

            if (
                token.Kind is TokenKind.EndOfFile or TokenKind.Semicolon or TokenKind.LeftBrace
                || (token.Kind == TokenKind.RightParen && depth == 0)
            )
            {
                return null;
            }

            depth +=
                token.Kind == TokenKind.LeftParen ? 1
                : token.Kind == TokenKind.RightParen ? -1
                : 0;

            if (
                depth == 0
                && token is { Kind: TokenKind.Identifier, Text: CheckLanguage.Argument }
                && tokens.PeekAt(i + 1).Kind == TokenKind.Colon
            )
            {
                return tokens.PeekAt(i + 2);
            }
        }
    }

    // A text that is the whole condition, past the ',' after it; null for anything else.
    private static Token? TryReadText(TokenStream tokens)
    {
        // Only named arguments follow a condition.
        var isWhole =
            tokens.Peek.Kind == TokenKind.RightParen
            || (
                tokens.Peek.Kind == TokenKind.Comma
                && (
                    tokens.PeekAt(2).Kind is TokenKind.RightParen or TokenKind.Cursor
                    || tokens.PeekAt(3).Kind == TokenKind.Colon
                )
            );

        if (tokens.Current.Kind != TokenKind.String || !isWhole)
        {
            return null;
        }

        var text = tokens.Advance();
        tokens.Accept(TokenKind.Comma);

        return text;
    }

    // Unread when there is an expression that cannot be read, which is then reported. `name:` at the start is the named
    // argument of a check that has no expression.
    private static WrittenCondition ReadExpression(TokenStream tokens, string name)
    {
        if (
            tokens.Current.Kind == TokenKind.RightParen
            || (tokens.Current.Kind == TokenKind.Identifier && tokens.Peek.Kind == TokenKind.Colon)
        )
        {
            return WrittenCondition.None;
        }

        var check = tokens.ReadCheck(
            $"'@{name}'",
            readsSession: AnnotationCatalog.Find(name)?.ReadsSession == true
        );

        if (check is null)
        {
            return WrittenCondition.Unread;
        }

        // Only the named arguments of the constraint follow an expression.
        var isFollowed = tokens.Accept(TokenKind.Comma)
            ? tokens.Current.Kind is TokenKind.RightParen or TokenKind.Cursor
                || (
                    tokens.Current.Kind == TokenKind.Identifier
                    && tokens.Peek.Kind == TokenKind.Colon
                )
            : tokens.Current.Kind == TokenKind.RightParen;

        if (!isFollowed)
        {
            tokens.Error($"expected ')' to close '@{name}('");
        }

        return isFollowed ? WrittenCondition.Of(check) : WrittenCondition.Unread;
    }
}
