using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;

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
    /// <summary>Those after the type, which an alias does not take.</summary>
    public IReadOnlyList<Annotation> Annotations { get; init; } = [];

    /// <summary>Those that were read after an alias without its <c>;</c>, and are of the declaration that follows.</summary>
    public IReadOnlyList<Annotation> FollowingAnnotations { get; init; } = [];

    /// <summary>The last token of the declaration, when it is not the last one read.</summary>
    public Token? LastToken { get; init; }

    /// <summary>
    /// Reads the alias at the word <c>alias</c>, or <see langword="null"/> after reporting that it has no name. A missing
    /// <c>;</c> skips nothing, so that what follows is still read.
    /// </summary>
    public static AliasSyntax? Read(TokenStream tokens)
    {
        tokens.Advance(); // 'alias'

        if (tokens.Current.Kind != TokenKind.Identifier || tokens.StartsDeclaration())
        {
            tokens.Error("expected a name after 'alias'");
            tokens.SkipUnfinished();

            return null;
        }

        var name = tokens.Advance();
        tokens.Said?.Declare(name, NameKind.Alias);

        if (!tokens.Expect(TokenKind.Equals, "'=' after the name of the alias"))
        {
            tokens.SkipUnfinished();

            return new AliasSyntax(name, Type: null, IsOptional: false);
        }

        var (type, isOptional) = ReadType(tokens);

        if (type is null)
        {
            return new AliasSyntax(name, Type: null, IsOptional: false);
        }

        CollectionOptions.RefuseInAlias(tokens, name.Text);
        isOptional |= tokens.Accept(TokenKind.Question);
        var read = LineAnnotations.ReadFollowing(tokens);
        var (annotations, following) = read;
        tokens.EndsItem(inBlock: false, startsNext: tokens.StartsItem);

        return new AliasSyntax(name, type, isOptional)
        {
            Annotations = annotations,
            FollowingAnnotations = following,
            LastToken = read.LastOfOwn,
        };
    }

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

        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(new ExpectedType(TypePlace.AliasType, []));
        }

        if (tokens.Current.Kind != TokenKind.Identifier || tokens.StartsDeclaration())
        {
            tokens.Error("expected the type that the alias names");
            tokens.SkipUnfinished();

            return (null, false);
        }

        var named = tokens.AdvanceTypeName();
        tokens.Said?.Type(named);
        var written = named.Text;

        var reference = new TypeReference(written)
        {
            Size = TypeSizeSyntax.StartsAt(tokens)
                ? TypeSizeSyntax.Read(tokens, written, $"Type '{written}'")
                : null,
        };

        return (reference, tokens.Accept(TokenKind.Question));
    }
}
