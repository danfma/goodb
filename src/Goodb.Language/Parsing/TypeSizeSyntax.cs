using System.Globalization;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Reads the <c>(n)</c> or <c>(p, s)</c> after the name of a type (079).</summary>
internal static class TypeSizeSyntax
{
    /// <summary>Whether a parenthesis of a size, and not one of named options, stands here.</summary>
    public static bool StartsAt(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.LeftParen
        && !(
            tokens.PeekAt(1).Kind == TokenKind.Identifier
            && tokens.PeekAt(2).Kind == TokenKind.Colon
        );

    /// <summary>
    /// The size of a <paramref name="dslType"/> that <paramref name="holder"/> says, read through its <c>)</c>; null once
    /// what is wrong with it is said.
    /// </summary>
    public static TypeSize? Read(TokenStream tokens, string dslType, string holder)
    {
        var location = tokens.LocationOf(tokens.Current);
        var numbers = ReadNumbers(tokens, out var isWellFormed);

        if (!TypeSize.IsTakenBy(dslType))
        {
            tokens.Report(
                DiagnosticDescriptors.MisplacedTypeSize,
                location,
                holder,
                $"only String and Decimal have one, and this is {dslType}"
            );

            return null;
        }

        var size = isWellFormed ? TypeSize.From(dslType, numbers) : null;

        if (size is null)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidTypeSize,
                location,
                holder,
                TypeSize.Expected(dslType)
            );
        }

        return size;
    }

    /// <summary>Reads and refuses the size that stands where none is taken, when one does.</summary>
    public static void Refuse(TokenStream tokens, string holder, string why)
    {
        if (!StartsAt(tokens))
        {
            return;
        }

        var location = tokens.LocationOf(tokens.Current);
        ReadNumbers(tokens, out _);
        tokens.Report(DiagnosticDescriptors.MisplacedTypeSize, location, holder, why);
    }

    // '(' number { ',' number } ')'. What is not that is skipped to the ')', and says so.
    private static List<int> ReadNumbers(TokenStream tokens, out bool isWellFormed)
    {
        var numbers = new List<int>();
        tokens.Advance(); // '('
        isWellFormed = false;

        while (tokens.Current.Kind == TokenKind.Number)
        {
            if (
                !int.TryParse(
                    tokens.Current.Text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var number
                )
            )
            {
                break;
            }

            numbers.Add(number);
            tokens.Advance();

            if (!tokens.Accept(TokenKind.Comma))
            {
                isWellFormed = tokens.Current.Kind == TokenKind.RightParen;

                break;
            }
        }

        SkipToClosing(tokens);

        return numbers;
    }

    private static void SkipToClosing(TokenStream tokens)
    {
        while (
            tokens.Current.Kind
                is not (
                    TokenKind.RightParen
                    or TokenKind.Semicolon
                    or TokenKind.LeftBrace
                    or TokenKind.RightBrace
                    or TokenKind.EndOfFile
                )
            && !(tokens.StartsNewLine && tokens.StartsTopLevelDeclarationWithAnnotations())
        )
        {
            tokens.Advance();
        }

        tokens.Accept(TokenKind.RightParen);
    }
}
