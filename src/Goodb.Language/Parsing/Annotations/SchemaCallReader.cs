using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Reads the call of a function of the database that a schema writes: that of <c>@default(name(…))</c>, with literals as
/// arguments (066), and that of a member of an index, with members too (101). A <c>module.</c> in front names the module
/// of the function (072); the former <c>module::</c> is read only to be refused.
/// </summary>
internal static class SchemaCallReader
{
    /// <summary>Null once what cannot be read of it is reported.</summary>
    /// <param name="tokens">The tokens, at the first of the call.</param>
    /// <param name="name">The name of the argument that the call is, if one is written.</param>
    /// <param name="isOfAnIndex">Whether it is a member of an index, whose arguments may be members.</param>
    public static AnnotationArgument? Read(TokenStream tokens, string? name, bool isOfAnIndex)
    {
        var first = tokens.Current;
        var usesColons = tokens.Peek.Kind == TokenKind.DoubleColon;
        var module = ReadModulePrefix(tokens);

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            if (tokens.IsAtCursor && usesColons)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            tokens.Error("expected a function name after the module");

            return null;
        }

        var called = tokens.Advance();

        if (!tokens.Expect(TokenKind.LeftParen, "'(' after the name of the function"))
        {
            if (tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            return null;
        }

        if (module is null && AggregateFunctions.IsName(called.Text))
        {
            if (SkipCallArguments(tokens))
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            tokens.Report(
                DiagnosticDescriptors.AggregateNotAllowedHere,
                tokens.LocationOf(called),
                called.Text,
                isOfAnIndex ? "an index" : "'@default'",
                AggregateRefusal.OutsideAQuery
            );

            return null;
        }

        var written = module is { } prefix ? prefix.Text + "." + called.Text : called.Text;

        tokens.Said?.Function(module, called);

        var takesNone =
            module?.Text == LanguageFunctions.Library
            && LanguageFunctions.Find(called.Text) is not { MayBeIndexKey: true };

        if (ReadArguments(tokens, written, isOfAnIndex) is not { } arguments)
        {
            return isOfAnIndex && tokens.IsAtCursor ? AskedArgument(tokens, name, takesNone) : null;
        }

        var call = new FunctionExpression(
            module?.Text,
            called.Text,
            new EquatableArray<Expression>([.. arguments]),
            tokens.LocationOf(first)
        )
        {
            UsesColons = usesColons,
        };

        if (!isOfAnIndex && module?.Text == LanguageFunctions.Library && !usesColons)
        {
            return OfLanguage(tokens, name, call, tokens.LocationBetween(first, tokens.Previous));
        }

        // A default is a value, as a literal is, and what an index calls stands where a member does.
        var kind = isOfAnIndex ? TokenKind.Identifier : TokenKind.DoubleColon;

        return new AnnotationArgument(name, IndexMember.TextOf(call), kind) { Call = call };
    }

    // 'std.now()' (105), the one function of the language that gives a default.
    private static AnnotationArgument? OfLanguage(
        TokenStream tokens,
        string? name,
        FunctionExpression call,
        LocationInfo location
    )
    {
        if (call.Name == LanguageFunctions.Now.Name && call.Arguments.Count == 0)
        {
            return new AnnotationArgument(name, MemberDefault.Clock, TokenKind.DoubleColon);
        }

        tokens.Report(
            DiagnosticDescriptors.InvalidOperand,
            location,
            LanguageFunctions.Find(call.Name) is null
                ? LanguageFunctions.Unknown(call.Name)
                : $"'{call.Written}' gives no default; of the functions of the language only '{MemberDefault.Clock}' does"
                    + (
                        LanguageFunctions.Find(call.Name) is { FollowsRulesOfZones: true }
                            ? "; " + ReasonsOfNoCall.StoreTheInstant
                            : string.Empty
                    )
        );

        return null;
    }

    // The place of an argument that is being written, whose entity is known only to who reads the annotation.
    private static AnnotationArgument AskedArgument(
        TokenStream tokens,
        string? name,
        bool takesNone
    ) =>
        new(name, string.Empty, TokenKind.Cursor)
        {
            IsOfCall = true,
            ExpectsClosing =
                takesNone || tokens.Previous.Kind is not (TokenKind.LeftParen or TokenKind.Comma),
        };

    private static bool SkipCallArguments(TokenStream tokens)
    {
        var depth = 1;
        var sawCursor = false;

        while (depth > 0 && tokens.Current.Kind != TokenKind.EndOfFile)
        {
            var token = tokens.Advance();

            if (token.Kind == TokenKind.Cursor)
            {
                sawCursor = true;
            }
            else if (token.Kind == TokenKind.LeftParen)
            {
                depth++;
            }
            else if (token.Kind == TokenKind.RightParen)
            {
                depth--;
            }
        }

        return sawCursor;
    }

    // The word of 'module.' or 'module::', if one is written.
    private static Token? ReadModulePrefix(TokenStream tokens)
    {
        if (tokens.Peek.Kind is not (TokenKind.Dot or TokenKind.DoubleColon))
        {
            return null;
        }

        var written = tokens.Advance();
        tokens.Advance(); // '.' or '::'

        return written;
    }

    // What stands between '(' and ')', past the latter; null after reporting what is no argument.
    private static List<Expression>? ReadArguments(
        TokenStream tokens,
        string function,
        bool isOfAnIndex
    )
    {
        var arguments = new List<Expression>();

        while (!tokens.Accept(TokenKind.RightParen))
        {
            // A default takes only literals, of which none can be offered.
            if (tokens.IsAtCursor && !isOfAnIndex)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            Expression? argument = ReadLiteral(tokens);

            if (argument is null && isOfAnIndex)
            {
                argument = ReadMember(tokens);
            }

            if (argument is null)
            {
                return Refused(tokens, function, isOfAnIndex);
            }

            arguments.Add(argument);

            if (!tokens.Accept(TokenKind.Comma) && tokens.Current.Kind != TokenKind.RightParen)
            {
                if (tokens.IsAtCursor && !isOfAnIndex)
                {
                    tokens.Asked?.Takes(new ExpectedWords([]));
                }

                return Refused(tokens, function, isOfAnIndex);
            }
        }

        return arguments;
    }

    private static List<Expression>? Refused(TokenStream tokens, string function, bool isOfAnIndex)
    {
        tokens.Report(
            isOfAnIndex
                ? DiagnosticDescriptors.IndexCallArgument
                : DiagnosticDescriptors.DefaultCallArgument,
            tokens.LocationOf(tokens.Current),
            function
        );

        return null;
    }

    // A name alone: 'reference.part', another call and 'session.name' are left for the caller to refuse.
    private static NameExpression? ReadMember(TokenStream tokens)
    {
        if (
            tokens.Current.Kind != TokenKind.Identifier
            || tokens.Peek.Kind is TokenKind.LeftParen or TokenKind.Dot or TokenKind.DoubleColon
        )
        {
            return null;
        }

        var location = tokens.LocationOf(tokens.Current);

        return new NameExpression(
            new EquatableArray<NameSegment>([new NameSegment(tokens.Advance().Text, location)]),
            location
        );
    }

    private static LiteralExpression? ReadLiteral(TokenStream tokens)
    {
        var location = tokens.LocationOf(tokens.Current);

        if (tokens.Current.Kind == TokenKind.Minus && tokens.Peek.IsNumber)
        {
            tokens.Advance();

            return new LiteralExpression(LiteralKind.Number, "-" + tokens.Advance().Text, location);
        }

        if (tokens.Current.IsNumber)
        {
            return new LiteralExpression(LiteralKind.Number, tokens.Advance().Text, location);
        }

        if (tokens.Current.Kind == TokenKind.String)
        {
            var text = TextLiteral.DecodeSchema(tokens.Advance().Text);

            return new LiteralExpression(LiteralKind.Text, text, location);
        }

        var isBoolean =
            tokens.Current is { Kind: TokenKind.Identifier, Text: "true" or "false" }
            && tokens.Peek.Kind is TokenKind.Comma or TokenKind.RightParen;

        return isBoolean
            ? new LiteralExpression(LiteralKind.Boolean, tokens.Advance().Text, location)
            : null;
    }
}
