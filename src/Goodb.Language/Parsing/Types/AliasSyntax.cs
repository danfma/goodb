namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary><c>alias := 'alias' Name '=' type ';'</c> (035).</summary>
/// <param name="Name">The name that is given.</param>
/// <param name="Type">
/// The type that it names, as written, or <see langword="null"/> for an alias that is not finished: it is broken, so
/// that what uses it says nothing more.
/// </param>
/// <param name="IsOptional">Whether a <c>?</c> stands in the type, which an alias does not take.</param>
internal sealed record AliasSyntax(Token Name, TypeReference? Type, bool IsOptional)
{
    /// <summary>
    /// Reads the alias at the word <c>alias</c>, or <see langword="null"/> after reporting that it has no name. A missing
    /// <c>;</c> skips nothing, so that what follows is still read.
    /// </summary>
    public static AliasSyntax? Read(TokenStream tokens)
    {
        tokens.Advance(); // 'alias'

        if (tokens.Current.Kind != TokenKind.Identifier || StartsDeclaration(tokens))
        {
            tokens.Error("expected a name after 'alias'");
            SkipHalfWritten(tokens);

            return null;
        }

        var name = tokens.Advance();

        if (!tokens.Expect(TokenKind.Equals, "'=' after the name of the alias"))
        {
            SkipHalfWritten(tokens);

            return new AliasSyntax(name, Type: null, IsOptional: false);
        }

        var (type, isOptional) = ReadType(tokens);

        if (type is null)
        {
            return new AliasSyntax(name, Type: null, IsOptional: false);
        }

        tokens.Expect(TokenKind.Semicolon, "';' after the alias");

        return new AliasSyntax(name, type, isOptional);
    }

    // An alias that is not finished takes nothing of the declaration that follows it.
    private static void SkipHalfWritten(TokenStream tokens)
    {
        if (!StartsDeclaration(tokens))
        {
            tokens.SkipStatement();
        }
    }

    // An annotation, or a word that begins a declaration with the name that follows it.
    private static bool StartsDeclaration(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Parameter
        || (
            tokens.Current.Kind == TokenKind.Identifier
            && tokens.Peek.Kind == TokenKind.Identifier
            && tokens.Current.Text
                is "entity"
                    or "abstract"
                    or "scalar"
                    or "trait"
                    or "alias"
                    or "query"
                    or "mutation"
                    or "group"
        );

    private static (TypeReference? Type, bool IsOptional) ReadType(TokenStream tokens)
    {
        if (CollectionSyntax.StartsAt(tokens))
        {
            if (CollectionSyntax.Read(tokens, readsOptional: true) is not { } collection)
            {
                return (null, false);
            }

            var type = collection.ToTypeReference();

            return (type, collection.IsOptional | tokens.Accept(TokenKind.Question));
        }

        if (tokens.Current.Kind != TokenKind.Identifier || StartsDeclaration(tokens))
        {
            tokens.Error("expected the type that the alias names");
            SkipHalfWritten(tokens);

            return (null, false);
        }

        var written = tokens.Advance().Text;

        return (new TypeReference(written), tokens.Accept(TokenKind.Question));
    }
}
