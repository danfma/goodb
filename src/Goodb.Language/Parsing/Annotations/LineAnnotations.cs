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
        // '@pure' is of no place of these, and the placement of it says where it goes (111).
        var misplaced = Before.Where(HasANewPlace).ToList();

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
            $"'{written(Written(All.Where(HasANewPlace)))}'"
        );
    }

    private static bool HasANewPlace(Annotation annotation) =>
        !RemovedAnnotationNames.Is(annotation) && annotation.Name != AnnotationCatalog.Pure;

    /// <summary>The annotations as they follow a type: each after a space.</summary>
    public static string Written(IEnumerable<Annotation> annotations) =>
        string.Concat(annotations.Select(x => " " + x.Text));
}
