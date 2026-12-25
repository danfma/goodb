namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary><c>alias := 'alias' Name '=' type ';'</c> (035).</summary>
/// <param name="Name">The name that is given.</param>
/// <param name="Type">The type that it names, as written.</param>
/// <param name="IsOptional">Whether a <c>?</c> stands in the type, which an alias does not take.</param>
internal sealed record AliasSyntax(Token Name, TypeReference Type, bool IsOptional)
{
    /// <summary>
    /// Reads the alias at the word <c>alias</c>, or <see langword="null"/> after reporting why there is none. A missing
    /// <c>;</c> skips nothing, so that what follows is still read.
    /// </summary>
    public static AliasSyntax? Read(TokenStream tokens)
    {
        tokens.Advance(); // 'alias'

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected a name after 'alias'");
            tokens.SkipStatement();

            return null;
        }

        var name = tokens.Advance();

        if (!tokens.Expect(TokenKind.Equals, "'=' after the name of the alias"))
        {
            tokens.SkipStatement();

            return null;
        }

        var (type, isOptional) = ReadType(tokens);

        if (type is null)
        {
            return null;
        }

        tokens.Expect(TokenKind.Semicolon, "';' after the alias");

        return new AliasSyntax(name, type, isOptional);
    }

    private static (TypeReference? Type, bool IsOptional) ReadType(TokenStream tokens)
    {
        if (CollectionSyntax.StartsAt(tokens))
        {
            if (CollectionSyntax.Read(tokens, readsOptional: true) is not { } collection)
            {
                return (null, false);
            }

            var type = new TypeReference(
                collection.Element.Text,
                collection.Kind,
                collection.Key?.Text
            );

            return (type, collection.IsOptional | tokens.Accept(TokenKind.Question));
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected the type that the alias names");
            tokens.SkipStatement();

            return (null, false);
        }

        var written = tokens.Advance().Text;

        return (new TypeReference(written), tokens.Accept(TokenKind.Question));
    }
}
