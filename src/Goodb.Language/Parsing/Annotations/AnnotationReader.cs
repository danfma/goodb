using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Reads the annotations of a declaration.</summary>
internal static class AnnotationReader
{
    public static List<Annotation> Read(TokenStream tokens)
    {
        var annotations = new List<Annotation>();

        while (StartsAnnotation(tokens.Current))
        {
            var at = tokens.Advance();

            // '@name' is one token; '@' alone has no name, whatever comes after it.
            if (at.Kind == TokenKind.Parameter)
            {
                annotations.Add(ReadOne(tokens, at, NameOf(at)));

                continue;
            }

            tokens.Report(
                DiagnosticDescriptors.SyntaxError,
                tokens.LocationOf(at),
                "expected the name of an annotation right after '@'"
            );

            // Read all the same when it is surely one, so that the space is the only thing reported.
            if (NamesAnnotation(tokens))
            {
                annotations.Add(ReadOne(tokens, at, tokens.Advance()));
            }
        }

        return annotations;
    }

    /// <summary>
    /// Reads those after the name of an entity or a trait, which takes them in front (038): each is refused, and
    /// returned to be applied all the same.
    /// </summary>
    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="declaration">What they go before, such as <c>entity User</c>.</param>
    public static List<Annotation> ReadAfterName(TokenStream tokens, string declaration)
    {
        var annotations = Read(tokens);

        foreach (var annotation in annotations)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                $"'@{annotation.Name}' goes before '{declaration}', not after its name"
            );
        }

        return annotations;
    }

    /// <summary>A string, a number or an identifier; <see langword="null"/> and an error for anything else.</summary>
    public static AnnotationArgument? ReadValue(TokenStream tokens, string? name)
    {
        if (tokens.Current.Kind == TokenKind.Minus && tokens.Peek.IsNumber)
        {
            tokens.Advance();

            return new AnnotationArgument(name, "-" + tokens.Advance().Text, TokenKind.Number);
        }

        if (
            !tokens.Current.IsNumber
            && tokens.Current.Kind is not (TokenKind.String or TokenKind.Identifier)
        )
        {
            tokens.Error("expected an argument value");

            return null;
        }

        var value = tokens.Advance();
        var kind = value.IsNumber ? TokenKind.Number : value.Kind;

        return new AnnotationArgument(name, value.Text, kind);
    }

    private static bool StartsAnnotation(Token token) =>
        token.Kind == TokenKind.Parameter || token is { Kind: TokenKind.Unknown, Text: "@" };

    private static bool NamesAnnotation(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && tokens.Peek.Kind != TokenKind.Colon
        && (
            AnnotationCatalog.Find(tokens.Current.Text) is not null
            || RemovedAnnotationNames.Is(tokens.Current.Text)
        );

    // The name alone, without the '@' that the token spans.
    private static Token NameOf(Token at) =>
        at with
        {
            Kind = TokenKind.Identifier,
            Start = at.Start + 1,
            Length = at.Length - 1,
            Column = at.Column + 1,
        };

    private static Annotation ReadOne(TokenStream tokens, Token at, Token name)
    {
        var arguments = new List<AnnotationArgument>();
        var hasParentheses = tokens.Accept(TokenKind.LeftParen);
        var opened = tokens.Position;
        Expression? check = null;
        var endsInComma = false;
        var isMalformed = false;

        if (!hasParentheses && name.Text == "check")
        {
            tokens.Error("expected '(' after '@check'");
            isMalformed = true;
        }

        if (hasParentheses)
        {
            var isRead =
                (name.Text != "check" || TryReadCheck(tokens, out check))
                && ReadArguments(
                    tokens,
                    arguments,
                    RemovedAnnotationNames.TakesDirection(name.Text)
                );

            endsInComma =
                tokens.Previous.Kind == TokenKind.Comma
                && tokens.Current.Kind == TokenKind.RightParen;

            isMalformed =
                !isRead || !tokens.Expect(TokenKind.RightParen, $"')' to close '@{name.Text}('");

            if (isMalformed)
            {
                tokens.SkipPastClosingParenthesis(opened);
            }
        }

        return new Annotation(
            name.Text,
            new EquatableArray<AnnotationArgument>([.. arguments]),
            check,
            tokens.TextFrom(at),
            tokens.LocationOf(name),
            endsInComma,
            isMalformed
        );
    }

    // False when there is an expression that cannot be read, which is then reported. `name:` at the start is the named
    // argument of a check that has no expression.
    private static bool TryReadCheck(TokenStream tokens, out Expression? check)
    {
        check = null;

        if (
            tokens.Current.Kind == TokenKind.RightParen
            || (tokens.Current.Kind == TokenKind.Identifier && tokens.Peek.Kind == TokenKind.Colon)
        )
        {
            return true;
        }

        check = tokens.ReadCheck();

        if (check is null)
        {
            return false;
        }

        // Only the named arguments of the constraint follow an expression.
        var isFollowed = tokens.Accept(TokenKind.Comma)
            ? tokens.Current.Kind == TokenKind.RightParen
                || (
                    tokens.Current.Kind == TokenKind.Identifier
                    && tokens.Peek.Kind == TokenKind.Colon
                )
            : tokens.Current.Kind == TokenKind.RightParen;

        if (!isFollowed)
        {
            tokens.Error("expected ')' to close '@check('");
        }

        return isFollowed;
    }

    // False when an argument could not be read, which is then reported.
    private static bool ReadArguments(
        TokenStream tokens,
        List<AnnotationArgument> arguments,
        bool takesDirection
    )
    {
        while (tokens.Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            var name = ReadArgumentName(tokens);
            var location = tokens.LocationOf(tokens.Current);

            var read = StartsCall(tokens) ? ReadCall(tokens, name) : ReadValue(tokens, name);

            if (read is not { } argument)
            {
                return false;
            }

            if (takesDirection && tokens.Current.Kind == TokenKind.Identifier)
            {
                if (tokens.Current.Text != "desc")
                {
                    tokens.Error("only 'desc' may follow a member of '@order_by'");

                    return false;
                }

                tokens.Advance();
                argument = argument with { IsDescending = true };
            }

            arguments.Add(argument with { Location = location });

            if (!tokens.Accept(TokenKind.Comma))
            {
                break;
            }
        }

        return true;
    }

    public static bool StartsCall(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && tokens.Peek.Kind is TokenKind.DoubleColon or TokenKind.LeftParen;

    // 'library::name()'.
    public static AnnotationArgument? ReadCall(TokenStream tokens, string? name)
    {
        if (tokens.Peek.Kind == TokenKind.LeftParen)
        {
            return RefuseDatabaseCall(tokens, tokens.Current, tokens.Current.Text);
        }

        var library = tokens.Advance();
        tokens.Advance();

        if (
            library.Text != NativeFunction.Now.Library
            && tokens.Current.Kind == TokenKind.Identifier
        )
        {
            return RefuseDatabaseCall(tokens, library, library.Text + "::" + tokens.Current.Text);
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected a native function name after '::'");

            return null;
        }

        var called = tokens.Advance();

        if (!tokens.Expect(TokenKind.LeftParen, "'(' after the native function name"))
        {
            return null;
        }

        var close = tokens.Current;

        if (!tokens.Expect(TokenKind.RightParen, "')' to close the native function call"))
        {
            return null;
        }

        if (NativeFunction.Find(library.Text, called.Text) is not { } function)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidOperand,
                tokens.LocationBetween(library, close),
                NativeFunction.Unknown(library.Text, called.Text)
            );

            return null;
        }

        return new AnnotationArgument(name, function.Call, TokenKind.DoubleColon);
    }

    // A function of the database (042) is not what '@default' writes into the definition of a column.
    private static AnnotationArgument? RefuseDatabaseCall(
        TokenStream tokens,
        Token at,
        string written
    )
    {
        tokens.Report(
            DiagnosticDescriptors.FunctionNotCalledHere,
            tokens.LocationOf(at),
            written,
            "'@default'"
        );

        return null;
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
