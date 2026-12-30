using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Records;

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
    // The word of each collection, which the parser reads by and a completion offers.
    private static readonly (string Word, ReferenceKind Kind)[] Kinds =
    [
        ("Set", ReferenceKind.Set),
        ("List", ReferenceKind.List),
        ("Bag", ReferenceKind.Bag),
        ("Map", ReferenceKind.Map),
    ];

    public static IEnumerable<string> Words => Kinds.Select(x => x.Word);

    /// <summary>The type as written: the one place where a collection in the text becomes a type.</summary>
    public TypeReference ToTypeReference() => new(Element.Text, Kind, Key?.Text);

    public static bool StartsAt(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && KindOf(tokens.Current.Text) is not null
        && tokens.Peek.Kind == TokenKind.LeftAngle;

    public static ReferenceKind? KindOf(string word)
    {
        foreach (var (name, kind) in Kinds)
        {
            if (name == word)
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the collection that <see cref="StartsAt"/> found, or <see langword="null"/> after reporting why there is none,
    /// with the rest of the statement skipped.
    /// </summary>
    /// <param name="tokens">The tokens, at the word of the collection.</param>
    /// <param name="readsOptional">
    /// Whether a <c>?</c> after a type inside is read, for the caller to refuse in its own words.
    /// </param>
    /// <param name="place">Where the types inside stand, for a completion.</param>
    /// <param name="scalars">The scalars declared until there, for a completion.</param>
    /// <param name="readsInlineRecord">
    /// Where the element may be a <c>record</c> written where it stands, as a migration writes it (048): reads its body.
    /// </param>
    public static CollectionSyntax? Read(
        TokenStream tokens,
        bool readsOptional = false,
        TypePlace place = TypePlace.AliasElement,
        IEnumerable<ScalarTypeModel>? scalars = null,
        System.Action? readsInlineRecord = null
    )
    {
        var first = tokens.Advance();
        tokens.Said?.Word(first, NameKind.CollectionType);
        var kind = KindOf(first.Text)!.Value;

        tokens.Expect(TokenKind.LeftAngle, "'<' after the collection kind");

        var key =
            kind == ReferenceKind.Map
                ? ReadName(tokens, "expected a map key type", readsOptional, KeyOf(place), scalars)
                : null;

        if (kind == ReferenceKind.Map)
        {
            if (key is null)
            {
                return null;
            }

            tokens.Expect(TokenKind.Comma, "',' between the map key and value types");
        }

        (Token Name, bool IsOptional) element;

        if (
            readsInlineRecord is not null
            && RecordWord.StartsAt(tokens)
            && tokens.Peek.Kind == TokenKind.LeftBrace
        )
        {
            element = (RecordWord.Take(tokens), false);
            readsInlineRecord();
        }
        else if (
            ReadName(tokens, "expected a target entity", readsOptional, place, scalars) is { } named
        )
        {
            element = named;
        }
        else
        {
            return null;
        }

        tokens.Expect(TokenKind.RightAngle, "'>' to close the collection type");

        return new CollectionSyntax(
            kind,
            first,
            key?.Name,
            element.Name,
            element.IsOptional || key is { IsOptional: true }
        );
    }

    private static TypePlace KeyOf(TypePlace element) =>
        element switch
        {
            TypePlace.MemberElement => TypePlace.MemberKey,
            TypePlace.FunctionElement => TypePlace.FunctionKey,
            TypePlace.AliasElement => TypePlace.AliasKey,
            _ => element,
        };

    // The type of the elements, where it is written after the key that is asked for.
    private static string? ElementAfter(TokenStream tokens) =>
        tokens.Peek.Kind == TokenKind.Comma && tokens.PeekAt(2).Kind == TokenKind.Identifier
            ? tokens.PeekAt(2).Text
            : null;

    // Whether the element at the cursor may be a record (048): in no 'Set', and in a collection that has a table of
    // its own, whose members name their columns. One whose type is not closed yet may still be given a table.
    private static bool MayHoldRecord(TokenStream tokens)
    {
        if (tokens.PeekAt(-2).Text == nameof(ReferenceKind.Set))
        {
            return false;
        }

        if (tokens.Peek.Kind != TokenKind.RightAngle)
        {
            return tokens.Peek.Kind == TokenKind.EndOfFile;
        }

        var options = OptionsAfter(tokens);

        return options.Contains("table") && !options.Contains("value");
    }

    // The options that are written as a text, in the parentheses after the element at the cursor, once its type is
    // closed: each a name after '(' or ',' and before ':' and the text, which a member as 'table: String' has not. A
    // parenthesis that is still open stops at a brace, before the next declaration.
    private static List<string> OptionsAfter(TokenStream tokens)
    {
        var options = new List<string>();

        if (
            tokens.Peek.Kind != TokenKind.RightAngle
            || tokens.PeekAt(2).Kind != TokenKind.LeftParen
        )
        {
            return options;
        }

        for (var offset = 3; ; offset++)
        {
            var token = tokens.PeekAt(offset);

            if (
                token.Kind
                is TokenKind.RightParen
                    or TokenKind.Semicolon
                    or TokenKind.LeftBrace
                    or TokenKind.RightBrace
                    or TokenKind.EndOfFile
            )
            {
                return options;
            }

            if (
                token.Kind == TokenKind.Identifier
                && tokens.PeekAt(offset - 1).Kind is TokenKind.LeftParen or TokenKind.Comma
                && tokens.PeekAt(offset + 1).Kind == TokenKind.Colon
                && tokens.PeekAt(offset + 2).Kind == TokenKind.String
            )
            {
                options.Add(token.Text);
            }
        }
    }

    // A name inside of the angle brackets, or null after reporting that there is none.
    private static (Token Name, bool IsOptional)? ReadName(
        TokenStream tokens,
        string expected,
        bool readsOptional,
        TypePlace place,
        IEnumerable<ScalarTypeModel>? scalars
    )
    {
        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedType(place, [.. scalars ?? []])
                {
                    Element = ElementAfter(tokens),
                    TakesRecord = place == TypePlace.MemberElement && MayHoldRecord(tokens),
                    HasTable =
                        place == TypePlace.MemberElement && OptionsAfter(tokens).Contains("table"),
                }
            );
        }

        if (tokens.Current.Kind != TokenKind.Identifier || tokens.StartsStatement())
        {
            tokens.Error(expected);
            tokens.SkipUnfinished();

            return null;
        }

        var name = tokens.AdvanceTypeName();
        tokens.Said?.Type(name);

        TypeSizeSyntax.Refuse(
            tokens,
            $"A value of a collection, '{name.Text}',",
            "it has no column of its own"
        );

        return (name, readsOptional && tokens.Accept(TokenKind.Question));
    }
}
