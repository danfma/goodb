using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;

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
    /// <param name="tokens">The tokens, at the <c>(</c>.</param>
    /// <param name="element">The entity whose members the values name, if the collection has one.</param>
    /// <param name="kind">The kind of the collection, for a completion.</param>
    /// <param name="read">What a collection of values says of them, for a completion.</param>
    public static IReadOnlyList<WrittenOption>? Read(
        TokenStream tokens,
        string? element = null,
        ReferenceKind? kind = null,
        ReadValues? read = null
    ) => ReadParentheses(tokens, isRemovedShared: false, element, kind, read);

    /// <summary>
    /// Reads removed <c>(part: member, …)</c> syntax on a reference so the parser can report <c>ORM105</c> or
    /// <c>ORM300</c> cleanly.
    /// </summary>
    public static IReadOnlyList<WrittenOption>? ReadShared(TokenStream tokens) =>
        ReadParentheses(tokens, isRemovedShared: true, element: null, kind: null, read: null);

    // The name of a pair is the word of an option of a collection, or a removed shared-part pair.
    private static List<WrittenOption>? ReadParentheses(
        TokenStream tokens,
        bool isRemovedShared,
        string? element,
        ReferenceKind? kind,
        ReadValues? read
    )
    {
        tokens.Advance(); // '('

        var content = tokens.Position;
        var options = new List<WrittenOption>();

        if (
            ReadList(
                tokens,
                TokenKind.RightParen,
                "')' to close the options",
                () => TryReadOption(tokens, options, isRemovedShared, element, kind, read)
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

    private static bool TryReadOption(
        TokenStream tokens,
        List<WrittenOption> options,
        bool isRemovedShared,
        string? element,
        ReferenceKind? kind,
        ReadValues? read
    )
    {
        if (tokens.IsAtCursor && kind is { } collection)
        {
            tokens.Asked?.Takes(
                new ExpectedOption(collection)
                {
                    Values = read,
                    Element = element,
                    Written = [.. options.Select(x => x.Name)],
                }
            );
        }

        if (tokens.Current.Kind != TokenKind.Identifier || tokens.StartsDeclaration())
        {
            tokens.Error("expected the name of an option");

            return false;
        }

        var name = tokens.Advance();

        if (!isRemovedShared)
        {
            tokens.Said?.Word(name, NameKind.CollectionOption);
        }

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
                () => TryReadValue(tokens, values, name.Text, element, ValueExpected())
            )
            : TryReadValue(tokens, values, name.Text, element, ValueExpected());

        options.Add(new WrittenOption(name.Text, values, isBracketed, tokens.LocationOf(name)));

        return isRead;

        // Made only at the cursor, which a build never reaches.
        Expectation? ValueExpected() =>
            !tokens.IsAtCursor || isRemovedShared ? null
            : read is not null && name.Text == CollectionOptions.From ? new ExpectedReadSource()
            : element is not null && read is not null && ReadTypeOf(name.Text) is { } type
                ? new ExpectedReadValue(element, type)
            : element is not null ? new ExpectedMemberName(element)
            : null;

        string? ReadTypeOf(string option) =>
            option == CollectionOptions.Value ? read!.Element
            : option == CollectionOptions.Key ? read!.Key
            : null;
    }

    private static bool TryReadValue(
        TokenStream tokens,
        List<WrittenValue> values,
        string option,
        string? element,
        Expectation? expected
    )
    {
        var isNegative = tokens.Current.Kind == TokenKind.Minus && tokens.Peek.IsNumber;

        if (isNegative)
        {
            tokens.Advance();
        }

        if (expected is not null)
        {
            tokens.Asked?.Takes(expected);
        }

        if (
            !tokens.Current.IsNumber
            && tokens.Current.Kind is not (TokenKind.String or TokenKind.Identifier)
        )
        {
            tokens.Error("expected the value of an option");

            return false;
        }

        if (element is not null && tokens.Current.Kind == TokenKind.Identifier)
        {
            Say(tokens, option, element);
        }

        // 'from:' names an entity, which may be written with its module (049).
        var value =
            option == CollectionOptions.From && tokens.Current.Kind == TokenKind.Identifier
                ? tokens.AdvanceTypeName()
                : tokens.Advance();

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

    // 'from:' names the entity; the value of every other option is a member of it.
    private static void Say(TokenStream tokens, string option, string element)
    {
        if (option == CollectionOptions.From)
        {
            tokens.Said?.Type(tokens.PeekTypeName());

            return;
        }

        tokens.Said?.MemberOf(element, tokens.LocationOf(tokens.Current), tokens.Current.Text);
    }
}
