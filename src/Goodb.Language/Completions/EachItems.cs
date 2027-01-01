using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What follows a '.' in the argument of a function that takes <c>collection.each.member</c> (087).</summary>
internal static class EachItems
{
    public static IEnumerable<Completion> After(
        NameExpression path,
        ReceiverType? receiver,
        AggregateKind kind,
        ScopeTypes types,
        CompletionSubject subject
    )
    {
        var last = path.Segments.Count - 1;

        // A member may be named 'each' too, and then the path has a type.
        if (
            receiver is null
            && last > 0
            && path.Segments[last].Text == EachForm.Word
            && ScopeTypes.ElementOf(types.Of(path.UpTo(last))) is { } item
        )
        {
            return MembersTaken(item, kind, subject);
        }

        var items = MemberItems.Of(receiver, subject);

        return
            receiver is ReceiverType.OfRows or ReceiverType.OfGroup
            && ScopeTypes.ElementOf(receiver) is { } element
            && MembersTaken(element, kind, subject).ToList() is { Count: > 0 } members
            ? items.Concat(EachOf(members))
            : items;
    }

    /// <summary>
    /// The groups, the collections of rows and the names of them in scope, each with the <c>each</c> that the function reads
    /// it by.
    /// </summary>
    public static IEnumerable<Completion> Collections(
        CursorScope scope,
        AggregateKind kind,
        ScopeTypes types,
        CompletionSubject subject
    ) =>
        scope
            .Names.SelectMany(x =>
                x.Origin == NameOrigin.Row
                    ? CollectionsOf(x, types, subject)
                    : [(Path: x.Text, Type: types.OfName(x))]
            )
            .Where(x =>
                x.Type is ReceiverType.OfRows or ReceiverType.OfGroup
                && ScopeTypes.ElementOf(x.Type) is { } item
                && MembersTaken(item, kind, subject).Any()
            )
            .Select(x => new Completion($"{x.Path}.{EachForm.Word}", CompletionKind.Keyword)
            {
                Rank = CompletionRank.Likely,
            });

    private static IEnumerable<(string Path, ReceiverType? Type)> CollectionsOf(
        ScopedName row,
        ScopeTypes types,
        CompletionSubject subject
    )
    {
        if (types.RowOf(row.Text) is not { } entity)
        {
            return [];
        }

        var access = row.MayHaveNoRow ? "?." : ".";

        return MemberItems
            .ReferencesToRows(entity, subject)
            .Select(x =>
                (
                    row.Text + access + x.Label,
                    types.MemberOf(new ReceiverType.OfRow(entity), x.Label)
                )
            );
    }

    private static IEnumerable<Completion> EachOf(IEnumerable<Completion> members) =>
        members
            .Select(x => x with { Label = $"{EachForm.Word}.{x.Label}" })
            .Prepend(
                new Completion(EachForm.Word, CompletionKind.Keyword)
                {
                    Rank = CompletionRank.Likely,
                }
            );

    private static IEnumerable<Completion> MembersTaken(
        ReceiverType item,
        AggregateKind kind,
        CompletionSubject subject
    )
    {
        // A reference of the item is no value, whatever the names of its members are.
        var taken = item switch
        {
            ReceiverType.OfRow row => row
                .Entity.Model.Properties.Where(x => IsTaken(kind, x.DslType))
                .Select(x => x.Name)
                .Concat(ComputedTaken(row.Entity, kind, subject)),
            ReceiverType.OfGroupShape shape => shape
                .Fields.Where(x =>
                    x.Type is ReceiverType.OfValue value && IsTaken(kind, value.Type)
                )
                .Select(x => x.Name),
            _ => [],
        };

        var names = new HashSet<string>(taken, StringComparer.Ordinal);

        return MemberItems.Of(item, subject).Where(x => names.Contains(x.Label));
    }

    // The members that an extension computes of the item (106).
    private static IEnumerable<string> ComputedTaken(
        CatalogEntity entity,
        AggregateKind kind,
        CompletionSubject subject
    )
    {
        var functions = subject.Entities.Functions.Written;

        return functions
            .RowMembers.Of(entity)
            .Where(x =>
                functions.Judged(x).ResultType is { } type && AggregateFunctions.Accepts(kind, type)
            )
            .Select(x => x.Function.MemberName);
    }

    private static bool IsTaken(AggregateKind kind, string type) =>
        AggregateFunctions.Accepts(kind, GoodbType.From(type));
}
