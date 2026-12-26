using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>
/// The <c>@order_by</c> and <c>@key</c> of before the options of a collection (034): read in full, so that the error shows
/// the declaration to write and what they say is still checked.
/// </summary>
internal static class RemovedCollectionAnnotation
{
    /// <summary>
    /// The option that says the same, or <see langword="null"/> when what the annotation was given is not what it took.
    /// </summary>
    private static WrittenOption? Option(Annotation annotation)
    {
        var arguments = annotation.Arguments;

        var isWhatItTook =
            arguments.Count > 0
            && (RemovedAnnotationNames.TakesDirection(annotation.Name) || arguments.Count == 1)
            && arguments.All(x => x.Name is null && x.Kind == TokenKind.Identifier);

        if (annotation.IsMalformed || !isWhatItTook)
        {
            return null;
        }

        return new WrittenOption(
            RemovedAnnotationNames.OptionName(annotation.Name),
            [.. arguments.Select(x => new WrittenValue(x.Value, x.Kind, x.IsDescending))],
            IsBracketed: arguments.Count > 1,
            annotation.Location
        );
    }

    /// <summary>
    /// Reports each of <paramref name="annotations"/> with the declaration to write, and adds to
    /// <paramref name="declared"/> what they said, so that the rest of the schema means the same.
    /// </summary>
    public static DeclaredOptions Declare(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        IReadOnlyList<WrittenOption> written,
        ReferenceKind kind,
        string declaration,
        DeclaredOptions declared
    )
    {
        if (annotations.Count == 0)
        {
            return declared;
        }

        var said = annotations
            .Select(Option)
            .OfType<WrittenOption>()
            .Where(x => CollectionOptions.Takes(kind, x.Name) && written.All(w => w.Name != x.Name))
            .GroupBy(x => x.Name)
            .Select(x => x.First())
            .ToList();

        WrittenOption[] options = [.. said, .. written];

        var newText =
            options.Length == 0
                ? $"'{declaration};'"
                : $"'{declaration}({string.Join<WrittenOption>(", ", options)});'";

        foreach (var annotation in annotations)
        {
            var option = RemovedAnnotationNames.OptionName(annotation.Name);

            var advice = CollectionOptions.Takes(kind, option)
                ? newText
                : $"{newText}, since a {kind} takes no '{option}'";

            tokens.Report(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                annotation.Location,
                $"'@{annotation.Name}'",
                advice
            );
        }

        return said.Aggregate(declared, CollectionOptions.With) with
        {
            IsRefused = true,
        };
    }
}
