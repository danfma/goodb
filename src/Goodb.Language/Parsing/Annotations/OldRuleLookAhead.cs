namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Looks past the annotations that start here, to tell what they were written in front of before anything reads them
/// (085).
/// </summary>
internal static class OldRuleLookAhead
{
    /// <summary>
    /// What the annotations that start here stand for, by what follows them. <paramref name="isInChange"/> says that
    /// they follow <c>add</c> or <c>remove</c>, where all but those of a member are rules.
    /// </summary>
    public static OldRuleSite SiteOfAnnotations(TokenStream tokens, bool isInChange)
    {
        if (!AnnotationReader.StartsAnnotation(tokens.Current))
        {
            return OldRuleSite.None;
        }

        var past = OffsetPastAnnotations(tokens);
        var next = tokens.PeekAt(past);

        if (isInChange)
        {
            var isMember =
                next.Kind == TokenKind.Identifier
                && tokens.PeekAt(past + 1).Kind == TokenKind.Colon;

            return isMember ? OldRuleSite.None : OldRuleSite.Change;
        }

        return SiteBefore(next);
    }

    // What the word after the annotations says they stand in front of.
    private static OldRuleSite SiteBefore(Token next)
    {
        var word = next.Kind == TokenKind.Identifier ? next.Text : string.Empty;

        return word switch
        {
            "entity" or "abstract" or "trait" or "external" or "adopt" or "create" =>
                OldRuleSite.Declaration,
            "alter" => OldRuleSite.Change,
            _ => OldRuleSite.None,
        };
    }

    // How far the first token after the annotations is, each with its database and its parentheses.
    private static int OffsetPastAnnotations(TokenStream tokens)
    {
        var (from, past) = tokens.AnnotationsLookedPast;

        if (tokens.Position >= from && tokens.Position < past)
        {
            return past - tokens.Position;
        }

        var offset = 0;

        while (AnnotationReader.StartsAnnotation(tokens.PeekAt(offset)))
        {
            offset++;

            if (tokens.PeekAt(offset).Kind == TokenKind.DoubleColon)
            {
                offset += 2;
            }

            if (tokens.PeekAt(offset).Kind == TokenKind.LeftParen)
            {
                offset = OffsetPastParentheses(tokens, offset);
            }
        }

        tokens.AnnotationsLookedPast = (tokens.Position, tokens.Position + offset);

        return offset;
    }

    private static int OffsetPastParentheses(TokenStream tokens, int offset)
    {
        var opened = offset;
        var depth = 0;

        do
        {
            var kind = tokens.PeekAt(offset).Kind;

            if (kind == TokenKind.EndOfFile)
            {
                return OffsetOfDeclaration(tokens, opened, offset);
            }

            depth +=
                kind == TokenKind.LeftParen ? 1
                : kind == TokenKind.RightParen ? -1
                : 0;

            offset++;
        } while (depth > 0);

        return offset;
    }

    // Parentheses that nothing closes run to the end of the file: what they stand in front of is then the first
    // declaration that is written inside them, which no condition holds.
    private static int OffsetOfDeclaration(TokenStream tokens, int from, int end)
    {
        for (var offset = from; offset < end; offset++)
        {
            if (
                SiteBefore(tokens.PeekAt(offset)) != OldRuleSite.None
                && tokens.PeekAt(offset + 1).Kind == TokenKind.Identifier
            )
            {
                return offset;
            }
        }

        return end;
    }
}
