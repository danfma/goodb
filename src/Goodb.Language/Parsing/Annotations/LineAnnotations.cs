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
    /// Reads those that follow a declaration which ends in <c>;</c>. Where the <c>;</c> is missing and another
    /// declaration follows, those on the lines after are left for it.
    /// </summary>
    /// <returns>Those of this declaration, and those of the one that follows.</returns>
    public static (List<Annotation> Own, List<Annotation> Next) ReadFollowing(TokenStream tokens)
    {
        var line = LineOf(tokens.LocationOf(tokens.Previous));
        var read = AnnotationReader.Read(tokens);

        if (tokens.Current.Kind == TokenKind.Semicolon || !tokens.StartsDeclaration())
        {
            return (read, []);
        }

        var own = read.TakeWhile(x => LineOf(x.Location) == line).ToList();

        return (own, [.. read.Skip(own.Count)]);
    }

    private static int LineOf(LocationInfo location) => location.LineSpan.Start.Line;
}
