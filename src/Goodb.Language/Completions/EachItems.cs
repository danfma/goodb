using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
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
                .Select(x => x.Name),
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

    private static bool IsTaken(AggregateKind kind, string type) =>
        AggregateFunctions.Accepts(kind, GoodbType.From(type));
}
