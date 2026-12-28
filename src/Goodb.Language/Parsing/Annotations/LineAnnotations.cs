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
    /// Reads those that follow a declaration which ends in <c>;</c>. Where the <c>;</c> is missing, the line of what
    /// stands before them is where they are cut, and where another declaration follows, those on the lines after are its.
    /// </summary>
    public static AnnotationsAfterDeclaration ReadFollowing(TokenStream tokens)
    {
        var line = tokens.Previous.Line;
        var start = tokens.Position;
        var read = AnnotationReader.Read(tokens);

        // Any '@name' of a later line, one inside of parentheses that are skipped as well; '@' alone names nothing.
        var laterLine = tokens.FirstReadSince(
            start,
            x => x.Kind == TokenKind.Parameter && x.Line != line
        );

        var isEnded = tokens.Current.Kind == TokenKind.Semicolon;
        var semicolonExpectedAt = isEnded ? tokens.Position : laterLine ?? tokens.Position;

        if (isEnded || !tokens.StartsDeclaration())
        {
            return new AnnotationsAfterDeclaration(read, [], semicolonExpectedAt);
        }

        var own = read.TakeWhile(x => LineOf(x.Location) == line).ToList();
        var next = read.Skip(own.Count).ToList();

        return new AnnotationsAfterDeclaration(own, next, semicolonExpectedAt)
        {
            LastOfOwn =
                next.Count == 0 ? null : tokens.PeekAt(semicolonExpectedAt - tokens.Position - 1),
        };
    }

    private static int LineOf(LocationInfo location) => location.LineSpan.Start.Line;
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
