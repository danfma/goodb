using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// What is wrong with the arguments of an annotation that stands where it may, save how many values a constraint takes.
/// </summary>
internal static class AnnotationArguments
{
    private const string Name = "name";

    /// <summary><see langword="null"/> when the arguments are those the annotation takes there.</summary>
    public static string? Fault(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    ) =>
        CommaFault(annotation)
        ?? NamedFault(definition, annotation)
        ?? PositionalFault(definition, annotation, target);

    private static string? CommaFault(Annotation annotation) =>
        annotation.EndsInComma ? "a ',' has an argument after it" : null;

    private static string? NamedFault(AnnotationDefinition definition, Annotation annotation)
    {
        var accepted =
            definition.Constraint is not null ? Name
            : definition.Name == AnnotationCatalog.Table ? AnnotationCatalog.Schema
            : null;

        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var argument in annotation.Arguments)
        {
            if (argument.Name is null)
            {
                if (seen.Count > 0)
                {
                    return "a positional argument comes before the named ones";
                }

                continue;
            }

            if (argument.Name != accepted)
            {
                return $"there is no argument '{argument.Name}:'";
            }

            if (!seen.Add(argument.Name))
            {
                return $"'{argument.Name}:' is written twice";
            }

            if (argument.Kind != TokenKind.String || argument.Value.Length == 0)
            {
                return $"'{argument.Name}:' takes a text, as in {argument.Name}: \"…\"";
            }
        }

        return null;
    }

    private static string? PositionalFault(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        var positional = annotation.Arguments.Where(x => x.Name is null).ToList();

        // Over an entity, `@primary` and `@unique` take the names of members.
        if (
            target.IsEntity
            && definition.Constraint is ConstraintKind.Primary or ConstraintKind.Unique
        )
        {
            return positional.All(x => x.Kind == TokenKind.Identifier)
                ? null
                : "members are named by their identifiers, not by texts";
        }

        // How many values a constraint takes, and of what form, is for the schema validator to say (ORM118).
        if (definition.Constraint is not null)
        {
            return null;
        }

        if (positional.Count < definition.Fewest || positional.Count > definition.Most)
        {
            return $"it takes {Count(definition)}";
        }

        if (
            definition.Name
                is AnnotationCatalog.Column
                    or AnnotationCatalog.Schema
                    or AnnotationCatalog.Table
            && positional.Any(x => x.Kind != TokenKind.String)
        )
        {
            return "a database name is a text";
        }

        if (
            definition.Name
                is AnnotationCatalog.Column
                    or AnnotationCatalog.Schema
                    or AnnotationCatalog.Table
            && positional.Any(x => x.Value.Length == 0)
        )
        {
            return "a database name cannot be empty";
        }

        return definition.Name == AnnotationCatalog.Table && annotation.Arguments.Count == 0
            ? "it takes a table, a 'schema:' or both"
            : null;
    }

    private static string Count(AnnotationDefinition definition) =>
        definition switch
        {
            { Most: 0 } => "no argument",
            { Most: int.MaxValue } => "one argument or more",
            { Fewest: 0 } => "one argument at most",
            { Fewest: 1 } => "one argument",
            _ => $"{definition.Fewest} arguments",
        };
}
