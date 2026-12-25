namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Reads the annotations that stand before a declaration.</summary>
internal static class AnnotationReader
{
    public static List<Annotation> Read(TokenStream tokens)
    {
        var annotations = new List<Annotation>();

        while (tokens.Current.Kind == TokenKind.At)
        {
            var at = tokens.Advance();

            if (tokens.Current.Kind != TokenKind.Identifier)
            {
                tokens.Error("expected an annotation name after '@'");

                continue;
            }

            annotations.Add(ReadOne(tokens, at));
        }

        return annotations;
    }

    /// <summary>A string, a number or an identifier; <see langword="null"/> and an error for anything else.</summary>
    public static AnnotationArgument? ReadValue(TokenStream tokens, string? name)
    {
        if (
            tokens.Current.Kind
            is not (TokenKind.String or TokenKind.Number or TokenKind.Identifier)
        )
        {
            tokens.Error("expected an argument value");

            return null;
        }

        var value = tokens.Advance();

        return new AnnotationArgument(name, value.Text, value.Kind);
    }

    private static Annotation ReadOne(TokenStream tokens, Token at)
    {
        var name = tokens.Advance();
        var arguments = new List<AnnotationArgument>();
        var hasParentheses = tokens.Accept(TokenKind.LeftParen);
        var expression = hasParentheses && name.Text == "check" ? ReadExpression(tokens) : [];

        if (hasParentheses)
        {
            ReadArguments(tokens, arguments);
            tokens.Expect(TokenKind.RightParen, $"')' to close '@{name.Text}('");
        }

        return new Annotation(
            name.Text,
            new EquatableArray<AnnotationArgument>([.. arguments]),
            new EquatableArray<CheckToken>([.. expression]),
            tokens.TextFrom(at),
            tokens.LocationOf(name)
        );
    }

    // `name:` at the start is the named argument of a check that has no expression.
    private static List<CheckToken> ReadExpression(TokenStream tokens)
    {
        if (tokens.Current.Kind == TokenKind.Identifier && tokens.Peek.Kind == TokenKind.Colon)
        {
            return [];
        }

        var expression = CheckExpressionReader.Read(tokens);
        tokens.Accept(TokenKind.Comma);

        return expression;
    }

    private static void ReadArguments(TokenStream tokens, List<AnnotationArgument> arguments)
    {
        while (tokens.Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            var name = ReadArgumentName(tokens);

            if (ReadValue(tokens, name) is not { } argument)
            {
                return;
            }

            arguments.Add(argument);

            if (!tokens.Accept(TokenKind.Comma))
            {
                return;
            }
        }
    }

    private static string? ReadArgumentName(TokenStream tokens)
    {
        if (tokens.Current.Kind != TokenKind.Identifier || tokens.Peek.Kind != TokenKind.Colon)
        {
            return null;
        }

        var name = tokens.Advance().Text;
        tokens.Advance();

        return name;
    }
}
