using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// The annotations of a declaration of one thing in a line: a member, a scalar or a module. Their place is after its
/// type, or its name (038). Those in front, where they stood before, are read all the same, so that nothing follows from
/// the old place but the one error that shows the declaration as it has to be written.
/// </summary>
/// <param name="Before">Those in front of the declaration.</param>
/// <param name="After">Those after its type, or its name.</param>
internal sealed record LineAnnotations(
    IReadOnlyList<Annotation> Before,
    IReadOnlyList<Annotation> After
)
{
    /// <summary>All of them, in the order read.</summary>
    public IReadOnlyList<Annotation> All => [.. Before, .. After];

    /// <summary>
    /// Reports <c>ORM105</c> once when some stand in front. Not when one of them cannot be read: that is said already,
    /// and its text is not one to write. A removed annotation is told about on its own, and is not in the text.
    /// </summary>
    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="what">What they stand in front of, such as <c>a member</c>.</param>
    /// <param name="written">The declaration with the given annotations in their place, without its <c>;</c>.</param>
    public void ReportOldPlace(TokenStream tokens, string what, System.Func<string, string> written)
    {
        var misplaced = Before.Where(x => !RemovedAnnotationNames.Is(x.Name)).ToList();

        if (misplaced.Count == 0 || All.Any(x => x.IsMalformed))
        {
            return;
        }

        // An annotation stands where its name does, past the '@', and so does what is wrong with it.
        tokens.Suggestions.Add(
            new RemovedFormSuggestion(
                misplaced[0].Location,
                tokens.SpanFrom(misplaced[0].Location.TextSpan.Start),
                []
            )
        );

        tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            misplaced[0].Location,
            $"an annotation before {what}",
            $"'{written(Written(All.Where(x => !RemovedAnnotationNames.Is(x.Name))))};'"
        );
    }

    /// <summary>The annotations as they follow a type: each after a space.</summary>
    public static string Written(IEnumerable<Annotation> annotations) =>
        string.Concat(annotations.Select(x => " " + x.Text));

    /// <summary>
    /// Reads the annotations of a top-level declaration without a body (Rule 7): those starting on the line where the
    /// preceding token ended (arguments inside parentheses may span lines). Outside an entity, an <c>@</c> on a later
    /// line belongs to the declaration below.
    /// </summary>
    public static AnnotationsAfterDeclaration ReadFollowing(TokenStream tokens)
    {
        var own = AnnotationReader.ReadOnSameLine(tokens);
        var afterOwn = tokens.Position;

        // Temporary Stage-1 compatibility: keep cross-line annotations that explicitly end in ';' (removed in final
        // Stage-1 refusal commit once the converter is in place).
        if (AnnotationReader.StartsAnnotation(tokens.Current) && EndsInSemicolon(tokens))
        {
            own.AddRange(AnnotationReader.Read(tokens));

            return new AnnotationsAfterDeclaration(own, [], tokens.Position);
        }

        return new AnnotationsAfterDeclaration(own, [], afterOwn);
    }

    private static bool EndsInSemicolon(TokenStream tokens)
    {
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
                var depth = 1;
                offset++;

                while (depth > 0 && tokens.PeekAt(offset).Kind != TokenKind.EndOfFile)
                {
                    var kind = tokens.PeekAt(offset).Kind;

                    if (kind == TokenKind.LeftParen)
                    {
                        depth++;
                    }
                    else if (kind == TokenKind.RightParen)
                    {
                        depth--;
                    }

                    offset++;
                }
            }
        }

        return tokens.PeekAt(offset).Kind is TokenKind.Semicolon or TokenKind.Equals;
    }
}

/// <summary>Those read after a declaration.</summary>
/// <param name="Own">Those of the declaration.</param>
/// <param name="Next">Those of the one that follows it, which are read too.</param>
/// <param name="SemicolonExpectedAt">
/// Where the <c>;</c> is, or is looked for where there is none: at the first annotation of a later line where there is none after them,
/// and else after them all.
/// </param>
internal readonly record struct AnnotationsAfterDeclaration(
    List<Annotation> Own,
    List<Annotation> Next,
    int SemicolonExpectedAt
)
{
    /// <summary>The last token of the declaration itself, when those of the next one were read after it.</summary>
    public Token? LastOfOwn { get; init; }

    public void Deconstruct(out List<Annotation> own, out List<Annotation> next) =>
        (own, next) = (Own, Next);
}
