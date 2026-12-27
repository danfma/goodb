using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written in the declarations of the schema, types aside.</summary>
internal static class SchemaItems
{
    public static IEnumerable<Completion> Annotations(ExpectedAnnotation expected)
    {
        // Where no declaration follows yet, an annotation may be of an entity or of a member.
        var targets = expected.Target is { } known
            ? [known]
            : new[]
            {
                new AnnotationTarget(DeclarationKind.Entity, "entity"),
                new AnnotationTarget(DeclarationKind.Member, "member"),
            };

        foreach (var definition in AnnotationCatalog.Definitions)
        {
            var target = targets.FirstOrDefault(x =>
                DeclarationAnnotations.Offers(definition, x, expected.Written)
                && AcceptsValueOf(definition, x)
            );

            if (target is null)
            {
                continue;
            }

            var needs = DeclarationAnnotations.NeedsArguments(definition, target);

            foreach (var name in NamesOf(definition, expected.Database))
            {
                yield return new Completion(name, CompletionKind.Annotation)
                {
                    Detail = "@" + name,
                    Rank = needs ? CompletionRank.Possible : CompletionRank.Likely,
                    Snippet = needs ? name + "($0)" : null,
                };
            }
        }
    }

    // How it may be written: after 'database::' only by those that are written for that database, and otherwise both
    // ways by those that take a database without requiring it.
    private static IEnumerable<string> NamesOf(AnnotationDefinition definition, string? database)
    {
        if (database is not null)
        {
            return DatabaseName.Named(database) is { } named && definition.Databases.Contains(named)
                ? [definition.Name]
                : [];
        }

        var prefixed = definition.Databases.Select(x => $"{x.Value}::{definition.Name}");

        return definition.RequiresDatabase ? prefixed : prefixed.Prepend(definition.Name);
    }

    // As the validator judges the type of what is annotated.
    private static bool AcceptsValueOf(AnnotationDefinition definition, AnnotationTarget target) =>
        definition.Constraint is not { } constraint
        || target.ValueType is not { } type
        || SchemaValidator.AppliesTo(constraint, GoodbType.From(type));

    public static IEnumerable<Completion> Bases(ExpectedBase expected) =>
        expected
            .Bases.Except(expected.Written)
            .Select(x => new Completion(x, CompletionKind.Trait) { Detail = "base" });

    public static IEnumerable<Completion> Options(ExpectedOption expected) =>
        CollectionOptions
            .NamesOf(expected.Kind)
            .Select(x => new Completion(x, CompletionKind.Option) { Written = x + ": " });

    public static IEnumerable<Completion> MemberNames(
        ExpectedMemberName expected,
        CompletionSubject subject
    )
    {
        var argumentName = expected.ArgumentName is { } name
            ? new[] { new Completion(name, CompletionKind.Option) { Written = name + ": " } }
            : [];

        if (expected.IsDefaultValue)
        {
            return [FunctionItems.LibraryCall()];
        }

        if (subject.Entities.Referred(subject.Module, expected.Entity) is not { } declared)
        {
            return argumentName;
        }

        var entity = declared.SeenFrom(string.Empty);

        return MemberItems
            .Properties(entity, subject)
            .Concat(MemberItems.References(entity, subject))
            .Concat(argumentName);
    }
}
