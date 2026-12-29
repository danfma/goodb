using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What is written about the other side of a <c>@foreign_key</c>, and what it does on a delete (076).</summary>
internal static class ForeignKeyItems
{
    public static IEnumerable<Completion> Actions() =>
        ForeignKeyActionWords.All.Select(x => new Completion(x, CompletionKind.Option)
        {
            Written = $"\"{x}\"",
        });

    public static IEnumerable<Completion> Targets(
        ExpectedForeignKeyTarget expected,
        CompletionSubject subject
    )
    {
        var entities = expected.Module is { } module
            ? subject.Entities.DeclaredBy(module)
            : subject.Entities.VisibleFrom(subject.Module);

        return entities.Select(x => TypeItems.Of(x, subject));
    }

    public static IEnumerable<Completion> Columns(
        ExpectedForeignKeyColumn expected,
        CompletionSubject subject
    )
    {
        if (subject.Entities.Meant(expected.Target, subject.Module) is not { } declared)
        {
            return [];
        }

        var entity = declared.SeenFrom(string.Empty);

        return MemberItems
            .SingleValueProperties(entity, subject)
            .Concat(MemberItems.ToOneReferences(entity, subject))
            .Concat(PartItems.OfSharedReferences(entity, subject))
            .Where(x => !expected.Written.Contains(x.Label));
    }
}
