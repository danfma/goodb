namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>A collection type as it stands in the text: <c>Set&lt;T&gt;</c>, <c>List&lt;T&gt;</c>, <c>Bag&lt;T&gt;</c> or <c>Map&lt;K, V&gt;</c>.</summary>
/// <param name="Kind">Which collection.</param>
/// <param name="First">The word that says which.</param>
/// <param name="Key">The type of the keys of a <c>Map</c>.</param>
/// <param name="Element">The type of the elements.</param>
/// <param name="IsOptional">Whether a <c>?</c> follows a type inside of it, where one was read.</param>
internal sealed record CollectionSyntax(
    ReferenceKind Kind,
    Token First,
    Token? Key,
    Token Element,
    bool IsOptional
)
{
    public static bool StartsAt(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && KindOf(tokens.Current.Text) is not null
        && tokens.Peek.Kind == TokenKind.LeftAngle;

    public static ReferenceKind? KindOf(string word) =>
        word switch
        {
            "Set" => ReferenceKind.Set,
            "List" => ReferenceKind.List,
            "Bag" => ReferenceKind.Bag,
            "Map" => ReferenceKind.Map,
            _ => null,
        };

    /// <summary>
    /// Reads the collection that <see cref="StartsAt"/> found, or <see langword="null"/> after reporting why there is none,
    /// with the rest of the statement skipped.
    /// </summary>
    /// <param name="tokens">The tokens, at the word of the collection.</param>
    /// <param name="readsOptional">
    /// Whether a <c>?</c> after a type inside is read, for the caller to refuse in its own words.
    /// </param>
    public static CollectionSyntax? Read(TokenStream tokens, bool readsOptional = false)
    {
        var first = tokens.Advance();
        var kind = KindOf(first.Text)!.Value;
        var isOptional = false;
        Token? key = null;

        tokens.Expect(TokenKind.LeftAngle, "'<' after the collection kind");

        if (kind == ReferenceKind.Map)
        {
            if (tokens.Current.Kind != TokenKind.Identifier)
            {
                tokens.Error("expected a map key type");
                tokens.SkipStatement();

                return null;
            }

            key = tokens.Advance();
            isOptional |= readsOptional && tokens.Accept(TokenKind.Question);
            tokens.Expect(TokenKind.Comma, "',' between the map key and value types");
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected a target entity");
            tokens.SkipStatement();

            return null;
        }

        var element = tokens.Advance();
        isOptional |= readsOptional && tokens.Accept(TokenKind.Question);
        tokens.Expect(TokenKind.RightAngle, "'>' to close the collection type");

        return new CollectionSyntax(kind, first, key, element, isOptional);
    }
}
