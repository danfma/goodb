using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary><c>nulls: same</c> of a <c>unique</c> (101), which <c>distinct_nulls: false</c> took the place of (#348).</summary>
internal static class RemovedNullsArgument
{
    private const string Name = "nulls";
    private const string Same = "same";

    public static bool Is(Annotation annotation) => annotation.Arguments.Any(x => x.Name == Name);

    /// <summary>Reports one, with what to write in its place.</summary>
    public static void Refuse(TokenStream tokens, Annotation annotation)
    {
        var argument = annotation.Arguments.First(x => x.Name == Name);
        var isSame = argument is { Kind: TokenKind.Identifier, Value: Same };

        tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            argument.Location ?? annotation.Location,
            isSame ? $"'{Name}: {Same}'" : $"'{Name}:'",
            isSame
                ? $"'{AnnotationArguments.DistinctNulls}: false'"
                : $"'{AnnotationArguments.DistinctNulls}: false' where two nulls are one value, "
                    + $"or '{AnnotationArguments.DistinctNulls}: true' where they are two"
        );
    }
}
