using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// <c>@order_by</c> and <c>@key</c> (034), which were removed, and the <c>@foreign_key(a) -> Target(b)</c> of an entity
/// (086), whose name a reference takes for another thing.
/// </summary>
internal static class RemovedAnnotationNames
{
    private const string OrderBy = "order_by";
    private const string Key = "key";

    public static bool Is(string name) => name is OrderBy or Key;

    /// <summary>Whether an annotation is one that was removed, by its name or by the target that it names.</summary>
    public static bool Is(Annotation annotation) =>
        Is(annotation.Name) || annotation.HasRemovedTarget;

    /// <summary>Whether a member of it may be followed by <c>desc</c>.</summary>
    public static bool TakesDirection(string name) => name == OrderBy;

    /// <summary>The option that says what the annotation said.</summary>
    public static string OptionName(string annotation) => annotation == OrderBy ? "order" : "key";

    /// <summary>Reports one where no collection is, so that there is no declaration to show.</summary>
    public static void Refuse(TokenStream tokens, Annotation annotation) =>
        tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            annotation.Location,
            $"'@{annotation.Name}'",
            annotation.Name == AnnotationCatalog.ForeignKey
                ? "a reference member with 'by (…)' instead"
                : $"'{OptionName(annotation.Name)}:' in parentheses after the type of a collection"
        );
}
