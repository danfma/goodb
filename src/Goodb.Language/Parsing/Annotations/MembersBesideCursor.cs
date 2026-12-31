using System.Collections.Generic;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// The members that a key or an index names around the cursor. The arguments that are read stop there, and what follows it
/// is of the same list.
/// </summary>
internal static class MembersBesideCursor
{
    /// <summary>
    /// The members of the parentheses whose first token is at <paramref name="first"/>: those before what has a name, and
    /// those of <c>include:</c>, which has none of the key, or of <c>per:</c>.
    /// </summary>
    public static IReadOnlyList<string> In(IReadOnlyList<Token> tokens, int first)
    {
        var members = new List<string>();
        var end = Read(tokens, first, members);

        while (tokens[end].Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            var isOtherList =
                tokens[end].Kind == TokenKind.Identifier
                && tokens[end].Text is (AnnotationArguments.Include or AnnotationArguments.Per);

            if (
                isOtherList
                && tokens[end + 1].Kind == TokenKind.Colon
                && tokens[end + 2].Kind == TokenKind.LeftParen
            )
            {
                Read(tokens, end + 3, members);

                return members;
            }

            end = Past(tokens, end);
        }

        return members;
    }

    // Reads the members of a list until its ')' or what has a name, and says where that is.
    private static int Read(IReadOnlyList<Token> tokens, int first, List<string> members)
    {
        var i = first;

        while (
            tokens[i].Kind is not (TokenKind.RightParen or TokenKind.EndOfFile)
            && tokens[i + 1].Kind != TokenKind.Colon
        )
        {
            var isMember =
                tokens[i].Kind == TokenKind.Identifier
                && (i == first || tokens[i - 1].Kind == TokenKind.Comma);

            if (!isMember)
            {
                i = Past(tokens, i);

                continue;
            }

            var isPart =
                tokens[i + 1].Kind == TokenKind.Dot && tokens[i + 2].Kind == TokenKind.Identifier;

            var after = i + (isPart ? 3 : 1);

            // The name of a function that is called is none of a member.
            if (tokens[after].Kind is not (TokenKind.LeftParen or TokenKind.Dot))
            {
                members.Add(
                    isPart ? PartName.Of(tokens[i].Text, tokens[i + 2].Text) : tokens[i].Text
                );
            }

            i = after;
        }

        return i;
    }

    // The token after this one, or after the parentheses that it opens.
    private static int Past(IReadOnlyList<Token> tokens, int index)
    {
        if (tokens[index].Kind != TokenKind.LeftParen)
        {
            return index + 1;
        }

        var depth = 0;

        for (var i = index; tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            depth +=
                tokens[i].Kind == TokenKind.LeftParen ? 1
                : tokens[i].Kind == TokenKind.RightParen ? -1
                : 0;

            if (depth == 0)
            {
                return i + 1;
            }
        }

        return tokens.Count - 1;
    }
}
