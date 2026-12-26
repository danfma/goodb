using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// The declaration that an <c>ORM105</c> writes anew. The new text says what the old one says, so what else is wrong with
/// the declaration would be refused in it too, and then no text is suggested. It is judged by what is wrong with its
/// file: what only the files of a project say together is not known yet.
/// </summary>
/// <param name="Reported">Where the <c>ORM105</c> stands.</param>
/// <param name="Declaration">The text of the declaration that is written anew.</param>
/// <param name="LeftOut">
/// What the new text leaves out or puts right: what is wrong there is not in it.
/// </param>
internal sealed record RemovedFormSuggestion(
    LocationInfo Reported,
    TextSpan Declaration,
    IReadOnlyList<TextSpan> LeftOut
)
{
    private const string Nothing =
        "the annotations in their place once what else is wrong with the declaration is fixed";

    /// <summary>The diagnostics, without the text of each suggestion that would be refused.</summary>
    /// <param name="diagnostics">What is told of the file.</param>
    /// <param name="suggestions">The declarations that an <c>ORM105</c> of it writes anew.</param>
    /// <param name="namesCollide">
    /// Whether column names are refused, which is told of one of the two members alone: no text is suggested then.
    /// </param>
    public static IReadOnlyList<DiagnosticInfo> Held(
        IReadOnlyList<DiagnosticInfo> diagnostics,
        IReadOnlyList<RemovedFormSuggestion> suggestions,
        bool namesCollide
    )
    {
        if (suggestions.Count == 0)
        {
            return diagnostics;
        }

        var errors = diagnostics
            .Where(x => x.IsError && x.Descriptor != DiagnosticDescriptors.RemovedDeclarationSyntax)
            .Select(x => x.Location)
            .OfType<LocationInfo>()
            .ToList();

        return [.. diagnostics.Select(x => Held(x, suggestions, errors, namesCollide))];
    }

    private static DiagnosticInfo Held(
        DiagnosticInfo diagnostic,
        IReadOnlyList<RemovedFormSuggestion> suggestions,
        IReadOnlyList<LocationInfo> errors,
        bool namesCollide
    )
    {
        var isRefused =
            diagnostic.Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax
            && suggestions.FirstOrDefault(x => x.Reported == diagnostic.Location) is { } suggestion
            && (namesCollide || errors.Any(suggestion.Writes));

        return isRefused
            ? diagnostic with
            {
                MessageArgs = new EquatableArray<string>([diagnostic.MessageArgs[0], Nothing]),
            }
            : diagnostic;
    }

    private bool Writes(LocationInfo error) =>
        error.FilePath == Reported.FilePath
        && Holds(Declaration, error.TextSpan)
        && !LeftOut.Any(x => Holds(x, error.TextSpan));

    private static bool Holds(TextSpan span, TextSpan error) =>
        error.Start >= span.Start && error.Start < span.End;
}
