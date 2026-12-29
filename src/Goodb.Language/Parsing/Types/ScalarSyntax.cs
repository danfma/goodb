using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// Reads <c>scalar := 'scalar' Name 'extending' Base [size] annotation* (';' | new line | removedBlock)</c>,
/// shared by <see cref="SchemaParser"/> and <see cref="UnitParser"/> (090).
/// </summary>
internal sealed record ScalarSyntax(
    Token Name,
    Token Base,
    TypeSize? Size,
    List<Annotation> BeforeBase,
    List<Annotation> After,
    RemovedBlock? RemovedBlock,
    LocationInfo? BlockLocation
)
{
    public static ScalarSyntax? Read(
        TokenStream tokens,
        System.Action? atExtending = null,
        System.Action? atBase = null,
        System.Func<Token, Token, TypeSize?>? readSize = null
    )
    {
        tokens.Advance(); // 'scalar'

        if (
            tokens.Current.Kind != TokenKind.Identifier
            || (tokens.StartsNewLine && tokens.StartsTopLevelDeclarationWithAnnotations())
        )
        {
            tokens.Error("expected a scalar type name after 'scalar'");
            tokens.SkipUnfinished();

            return null;
        }

        var nameToken = tokens.Advance();
        tokens.Said?.Declare(nameToken, NameKind.Scalar);
        var beforeBase = AnnotationReader.ReadForMember(tokens);
        atExtending?.Invoke();

        if (!tokens.IsKeyword("extending"))
        {
            ClearCursorIn(tokens, beforeBase);
            tokens.Error("expected 'extending' after the scalar name");
            tokens.SkipUnfinished();

            return null;
        }

        tokens.Advance(); // 'extending'
        atBase?.Invoke();

        if (
            tokens.Current.Kind != TokenKind.Identifier
            || (tokens.StartsNewLine && tokens.StartsTopLevelDeclarationWithAnnotations())
        )
        {
            ClearCursorIn(tokens, beforeBase);
            tokens.Error("expected a base type after 'extending'");
            tokens.SkipUnfinished();

            return null;
        }

        var baseToken = tokens.AdvanceTypeName();
        tokens.Said?.Type(baseToken);

        var size =
            readSize is not null ? readSize(nameToken, baseToken)
            : TypeSizeSyntax.StartsAt(tokens)
                ? TypeSizeSyntax.Read(tokens, baseToken.Text, $"Scalar '{nameToken.Text}'")
            : null;

        var after = AnnotationReader.ReadOnSameLine(tokens);
        var (removedBlock, blockLocation) = ReadTail(tokens);

        return new ScalarSyntax(
            nameToken,
            baseToken,
            size,
            beforeBase,
            after,
            removedBlock,
            blockLocation
        );
    }

    // An annotation that stands where none may is offered nothing.
    private static void ClearCursorIn(TokenStream tokens, List<Annotation> annotations)
    {
        if (annotations.Any(x => x.Cursor != AnnotationCursor.None))
        {
            tokens.Asked?.Clear();
        }
    }

    private static (RemovedBlock? Block, LocationInfo? Location) ReadTail(TokenStream tokens)
    {
        if (tokens.Current.Kind == TokenKind.LeftBrace)
        {
            var location = tokens.LocationOf(tokens.Current);

            return (RemovedBlock.Read(tokens), location);
        }

        tokens.EndsItem(inBlock: false, startsNext: tokens.StartsItem);

        return (null, null);
    }
}
