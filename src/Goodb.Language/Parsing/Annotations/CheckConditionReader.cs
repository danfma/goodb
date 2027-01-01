using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// The condition that stands first in the parentheses of a <c>check</c> or of a policy, and that of <c>where:</c> of an
/// index (063): GoodbQL, and for a <c>check</c> and an index also SQL (061), which <c>language:</c> says, wherever it
/// is written in the parentheses.
/// </summary>
internal static class CheckConditionReader
{
    private const string Check = "check";

    private const string SqlOfMemberCheck =
        "@check(\"length(code) = 11\", language: \"sql\", name: \"code_length\")";

    // A rule is also added by 'alter entity', which has no 'rules' block: the example of one names no place.
    private const string SqlOfRuleCheck =
        "check(\"length(code) = 11\", language: \"sql\", name: \"code_length\")";

    private const string SqlOfAnIndex =
        "index(code, where: \"deleted_at IS NULL\", language: \"sql\", name: \"ix_code\")";

    private const string SqlOfNoOverlap =
        "postgres::no_overlap(starts, ends, where: \"cancelled_at IS NULL\", language: \"sql\", name: \"ex_starts\")";

    /// <summary>
    /// Reads the condition that stands first, or reports why it cannot be read. That of an index stands after
    /// <c>where:</c>, so only its language is taken here.
    /// </summary>
    public static WrittenCondition Read(TokenStream tokens, string annotation, bool isRule)
    {
        var isCheck = annotation == Check;
        var isOfAnIndex = AnnotationCatalog.ReadsAsAnIndex(annotation);
        var written = isCheck || isOfAnIndex ? LanguageWritten(tokens) : null;

        var unknown = written is { } language && !IsLanguage(language) ? written : null;

        // That of an index is said at its 'where:', once the members before it are read.
        if (unknown is { } other && !isOfAnIndex)
        {
            return RefuseLanguage(tokens, other);
        }

        var asSaid = WrittenCondition.None with
        {
            IsSql = written is { Text: CheckLanguage.Sql },
            IsLanguageWritten = written is not null,
            UnknownLanguage = unknown,
        };

        if (isOfAnIndex)
        {
            return asSaid;
        }

        if (isCheck && TryReadText(tokens) is { } text)
        {
            if (!tokens.Accept(TokenKind.Comma) && tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));

                return WrittenCondition.Unread;
            }

            return asSaid with
            {
                Text = text,
            };
        }

        // Before the condition is read, since SQL without quotes does not read as GoodbQL.
        if (asSaid.IsSql)
        {
            return RefuseSqlWithoutText(
                tokens,
                written!.Value,
                ExampleFor(tokens, annotation, isRule, SqlOfRuleCheck, SqlOfMemberCheck)
            );
        }

        return ReadExpression(tokens, annotation, isRule);
    }

    /// <summary>The condition after <c>where:</c> of an index, in the language that the annotation says.</summary>
    public static WrittenCondition ReadOfIndex(
        TokenStream tokens,
        string annotation,
        WrittenCondition language,
        bool isRule
    )
    {
        if (language.UnknownLanguage is { } unknown)
        {
            return RefuseLanguage(tokens, unknown);
        }

        if (TryReadText(tokens) is { } text)
        {
            return language with { Text = text };
        }

        if (language.IsSql)
        {
            var example = annotation == AnnotationCatalog.NoOverlap ? SqlOfNoOverlap : SqlOfAnIndex;

            return RefuseSqlWithoutText(
                tokens,
                tokens.Current,
                ExampleFor(tokens, annotation, isRule, example, example)
            );
        }

        var condition = tokens.ReadCheck(
            RuleNaming.Quoted(tokens, annotation, isRule),
            readsNow: true
        );

        return condition is null
            ? WrittenCondition.Unread
            : language with
            {
                Expression = condition,
            };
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
            RuleNaming.Quoted(tokens, annotation.Name, annotation.IsRule),
            condition.IsLanguageWritten ? null : CheckLanguage.SqlNote,
            takesFunctions: annotation.Name == Check
        );

        return annotation with
        {
            Check = expression,
            IsMalformed = expression is null,
        };
    }

    // In front of an entity or after its name, the rule goes in the 'rules' block, so the example shows it there.
    private static string ExampleFor(
        TokenStream tokens,
        string annotation,
        bool isRule,
        string rule,
        string member
    )
    {
        if (!RuleNaming.IsNamedAsRule(tokens, annotation, isRule))
        {
            return member;
        }

        return tokens.OldRuleSite == OldRuleSite.Declaration ? $"rules {{ {rule} }}" : rule;
    }

    private static WrittenCondition RefuseLanguage(TokenStream tokens, Token written)
    {
        tokens.Report(
            DiagnosticDescriptors.UnknownCheckLanguage,
            tokens.LocationOf(written),
            written.Text
        );

        return WrittenCondition.Unread;
    }

    private static WrittenCondition RefuseSqlWithoutText(
        TokenStream tokens,
        Token at,
        string example
    )
    {
        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(new ExpectedWords([]));
        }

        tokens.Report(DiagnosticDescriptors.SqlCheckWithoutText, tokens.LocationOf(at), example);

        return WrittenCondition.Unread;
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
                var value = tokens.PeekAt(i + 2);

                return value.Kind == TokenKind.Cursor ? null : value;
            }
        }
    }

    // A text that is the whole condition, past the ',' after it; null for anything else.
    private static Token? TryReadText(TokenStream tokens)
    {
        // Only named arguments follow a condition.
        var isWhole =
            tokens.Peek.Kind is TokenKind.RightParen or TokenKind.Cursor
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

        return tokens.Advance();
    }

    // Unread when there is an expression that cannot be read, which is then reported. `name:` at the start is the named
    // argument of a check that has no expression.
    private static WrittenCondition ReadExpression(TokenStream tokens, string name, bool isRule)
    {
        if (
            tokens.Current.Kind == TokenKind.RightParen
            || (tokens.Current.Kind == TokenKind.Identifier && tokens.Peek.Kind == TokenKind.Colon)
        )
        {
            return WrittenCondition.None;
        }

        var check = tokens.ReadCheck(
            RuleNaming.Quoted(tokens, name, isRule),
            readsSession: AnnotationCatalog.Find(name)?.ReadsSession == true,
            readsNow: name == Check,
            takesFunctions: name == Check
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
            if (tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            var prefix = RuleNaming.PrefixOf(tokens, name, isRule);

            tokens.Error($"expected ')' to close '{prefix}{name}('");
        }

        return isFollowed ? WrittenCondition.Of(check) : WrittenCondition.Unread;
    }
}
