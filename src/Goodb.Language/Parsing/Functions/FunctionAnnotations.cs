using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>What stands before <c>function</c>, which is <c>@pure</c> alone (111).</summary>
internal static class FunctionAnnotations
{
    /// <summary>Refuses what means nothing there, and gives the function of the database with what the rest says of it.</summary>
    public static DatabaseFunction? Apply(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        FunctionDeclaration declaration
    )
    {
        var kind = declaration.OfTheDatabase switch
        {
            null => DeclarationKind.WrittenFunction,
            { GivesNothing: true } => DeclarationKind.FunctionWithoutResult,
            _ => DeclarationKind.Function,
        };

        var declared = DeclarationAnnotations.Read(
            tokens,
            [.. annotations.Where(IsOfAFunction)],
            new AnnotationTarget(kind, declaration.Name)
        );

        return declaration.OfTheDatabase is { } function
            ? function with
            {
                IsPure = declared.IsPure,
            }
            : null;
    }

    public static bool IsOfAFunction(Annotation annotation) =>
        annotation.Name == AnnotationCatalog.Pure;
}
