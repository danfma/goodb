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
    private const string OrderBy = "order_by";
    private const string Key = "key";

    public static bool Is(string name) => name is OrderBy or Key;

    /// <summary>Whether a member of it may be followed by <c>desc</c>.</summary>
    public static bool TakesDirection(string name) => name == OrderBy;

    /// <summary>The option that says what the annotation said.</summary>
    private static string OptionName(string annotation) =>
        annotation == OrderBy ? CollectionOptions.Order : CollectionOptions.Key;

    /// <summary>
    /// The option that says the same, or <see langword="null"/> when what the annotation was given is not what it took.
    /// </summary>
    private static WrittenOption? Option(Annotation annotation)
    {
        var arguments = annotation.Arguments;

        var isWhatItTook =
            arguments.Count > 0
            && (annotation.Name == OrderBy || arguments.Count == 1)
            && arguments.All(x => x.Name is null && x.Kind == TokenKind.Identifier);

        if (annotation.IsMalformed || !isWhatItTook)
        {
            return null;
        }

        return new WrittenOption(
            OptionName(annotation.Name),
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
            var option = OptionName(annotation.Name);

            var advice = CollectionOptions.Takes(kind, option)
                ? newText
                : $"{newText}, since a {kind} takes no '{option}'";

            tokens.Report(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                annotation.Location,
                "@" + annotation.Name,
                advice
            );
        }

        return said.Aggregate(declared, CollectionOptions.With) with
        {
            IsRefused = true,
        };
    }

    /// <summary>Reports one where no collection is, so that there is no declaration to show.</summary>
    public static void Refuse(TokenStream tokens, Annotation annotation) =>
        tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            annotation.Location,
            "@" + annotation.Name,
            $"'{OptionName(annotation.Name)}:' in parentheses after the type of a collection"
        );
}
