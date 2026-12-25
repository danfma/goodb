namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>
/// Reads <c>(name: value, …)</c>, where a value is one item or a list of items in brackets. It takes any name and any
/// value, so that an option that comes later needs nothing here; what they may be is for <see cref="CollectionOptions"/>
/// to say.
/// </summary>
internal static class CollectionOptionsReader
{
    /// <summary>
    /// The options at the <c>(</c> that comes next, or <see langword="null"/> once what cannot be read is reported and
    /// skipped.
    /// </summary>
    public static IReadOnlyList<WrittenOption>? Read(TokenStream tokens)
    {
        tokens.Advance(); // '('

        var content = tokens.Position;
        var options = new List<WrittenOption>();

        if (
            ReadList(
                tokens,
                TokenKind.RightParen,
                "')' to close the options",
                () => TryReadOption(tokens, options)
            )
        )
        {
            return options;
        }

        tokens.SkipPastClosingParenthesis(content);

        return null;
    }

    // Items separated by ',' up to what closes them; none at all is for the caller to judge.
    private static bool ReadList(
        TokenStream tokens,
        TokenKind closing,
        string expected,
        System.Func<bool> readItem
    )
    {
        if (tokens.Accept(closing))
        {
            return true;
        }

        do
        {
            if (!readItem())
            {
                return false;
            }
        } while (tokens.Accept(TokenKind.Comma));

        return tokens.Expect(closing, expected);
    }

    private static bool TryReadOption(TokenStream tokens, List<WrittenOption> options)
    {
        if (tokens.Current.Kind != TokenKind.Identifier || tokens.StartsDeclaration())
        {
            tokens.Error("expected the name of an option");

            return false;
        }

        var name = tokens.Advance();

        if (!tokens.Expect(TokenKind.Colon, $"':' after '{name.Text}'"))
        {
            return false;
        }

        var values = new List<WrittenValue>();
        var isBracketed = tokens.Accept(TokenKind.LeftBracket);

        var isRead = isBracketed
            ? ReadList(
                tokens,
                TokenKind.RightBracket,
                "']' to close the list",
                () => TryReadValue(tokens, values)
            )
            : TryReadValue(tokens, values);

        options.Add(new WrittenOption(name.Text, values, isBracketed, tokens.LocationOf(name)));

        return isRead;
    }

    private static bool TryReadValue(TokenStream tokens, List<WrittenValue> values)
    {
        var isNegative = tokens.Current.Kind == TokenKind.Minus && tokens.Peek.IsNumber;

        if (isNegative)
        {
            tokens.Advance();
        }

        if (
            !tokens.Current.IsNumber
            && tokens.Current.Kind is not (TokenKind.String or TokenKind.Identifier)
        )
        {
            tokens.Error("expected the value of an option");

            return false;
        }

        var value = tokens.Advance();
        var kind = value.IsNumber ? TokenKind.Number : value.Kind;
        var isDescending = kind == TokenKind.Identifier && tokens.IsKeyword("desc");

        if (isDescending)
        {
            tokens.Advance();
        }

        values.Add(
            new WrittenValue(isNegative ? "-" + value.Text : value.Text, kind, isDescending)
        );

        return true;
    }
}
