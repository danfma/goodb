using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing.Sessions;

/// <summary><c>session := 'session' name ':' Type annotation* ';'</c> (041).</summary>
/// <param name="Name">The name of the value.</param>
/// <param name="Type">
/// Its type as written, or <see langword="null"/> for a declaration that is not finished or names a collection.
/// </param>
/// <param name="IsOptional">Whether a <c>?</c> follows the type, which a session value does not take.</param>
internal sealed record SessionSyntax(Token Name, Token? Type, bool IsOptional)
{
    /// <summary>Those after the type.</summary>
    public IReadOnlyList<Annotation> Annotations { get; init; } = [];

    /// <summary>Those read after a declaration without its <c>;</c>, which are of the next one.</summary>
    public IReadOnlyList<Annotation> FollowingAnnotations { get; init; } = [];

    /// <summary>The last token of the declaration, when it is not the last one read.</summary>
    public Token? LastToken { get; init; }

    /// <summary>Reads at the word <c>session</c>; <see langword="null"/> after reporting that there is no name.</summary>
    public static SessionSyntax? Read(TokenStream tokens, ExpectedType? asked = null)
    {
        tokens.Advance(); // 'session'

        if (tokens.Current.Kind != TokenKind.Identifier || tokens.Peek.Kind != TokenKind.Colon)
        {
            tokens.Error("expected 'name: Type' after 'session'");
            tokens.SkipUnfinished();

            return null;
        }

        var name = tokens.Advance();
        tokens.Advance(); // ':'

        if (tokens.IsAtCursor && asked is not null)
        {
            tokens.Asked?.Takes(asked);
        }

        if (CollectionSyntax.StartsAt(tokens))
        {
            tokens.Error("a session value is one value, not a collection");
            tokens.SkipUnfinished();

            return null;
        }

        if (
            tokens.Current.Kind != TokenKind.Identifier
            || (tokens.StartsNewLine && tokens.StartsTopLevelDeclarationWithAnnotations())
        )
        {
            tokens.Error("expected the type of the session value");
            tokens.SkipUnfinished();

            return new SessionSyntax(name, Type: null, IsOptional: false);
        }

        var type = tokens.AdvanceTypeName();

        TypeSizeSyntax.Refuse(
            tokens,
            $"Session value '{name.Text}'",
            "the size is of a column, and a session value has none"
        );

        var isOptional = tokens.Accept(TokenKind.Question);
        var read = LineAnnotations.ReadFollowing(tokens);
        var (annotations, following) = read;
        tokens.EndsItem(inBlock: false, startsNext: tokens.StartsItem);

        return new SessionSyntax(name, type, isOptional)
        {
            Annotations = annotations,
            FollowingAnnotations = following,
            LastToken = read.LastOfOwn,
        };
    }
}
