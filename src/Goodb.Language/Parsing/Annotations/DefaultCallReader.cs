using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Reads the call of <c>@default(name(…))</c> (066): a function of the database with literals as arguments. A
/// <c>module.</c> in front names the module of the function (072); the former <c>module::</c> is read only to be
/// refused.
/// </summary>
internal static class DefaultCallReader
{
    /// <summary>Null once what cannot be read of it is reported.</summary>
    public static AnnotationArgument? Read(TokenStream tokens, string? name)
    {
        var first = tokens.Current;
        var usesColons = tokens.Peek.Kind == TokenKind.DoubleColon;
        var module = ReadModulePrefix(tokens);

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            if (tokens.IsAtCursor && (usesColons || module?.Text == NativeFunction.Now.Library))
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
                "'@default'"
            );

            return null;
        }

        var written = module is { } prefix ? prefix.Text + "." + called.Text : called.Text;

        tokens.Said?.Function(module, called);

        if (ReadArguments(tokens, written) is not { } arguments)
        {
            return null;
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

        var text = written + "(" + string.Join(", ", arguments.Select(AsWritten)) + ")";

        return new AnnotationArgument(name, text, TokenKind.DoubleColon) { Call = call };
    }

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

    // What stands between '(' and ')', past the latter; null after reporting what is no literal.
    private static List<LiteralExpression>? ReadArguments(TokenStream tokens, string function)
    {
        var arguments = new List<LiteralExpression>();

        while (!tokens.Accept(TokenKind.RightParen))
        {
            // Only literals are taken, of which none can be offered.
            if (tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            if (ReadLiteral(tokens) is not { } literal)
            {
                return Refused(tokens, function);
            }

            arguments.Add(literal);

            if (!tokens.Accept(TokenKind.Comma) && tokens.Current.Kind != TokenKind.RightParen)
            {
                if (tokens.IsAtCursor)
                {
                    tokens.Asked?.Takes(new ExpectedWords([]));
                }

                return Refused(tokens, function);
            }
        }

        return arguments;
    }

    private static List<LiteralExpression>? Refused(TokenStream tokens, string function)
    {
        tokens.Report(
            DiagnosticDescriptors.DefaultCallArgument,
            tokens.LocationOf(tokens.Current),
            function
        );

        return null;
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

    private static string AsWritten(LiteralExpression literal) =>
        literal.Kind == LiteralKind.Text ? TextLiteral.QuoteSchema(literal.Text) : literal.Text;
}
