using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// What may be looked for in a collection of values (037, 048), and the key of an item of a map (047): what is known to
/// be of a type that it cannot hold is not offered. A row, a <c>let</c> and a <c>with</c> name are, as what is meant may
/// be a member of them.
/// </summary>
internal static class SoughtItems
{
    public static IEnumerable<Completion> In(
        SearchedCollection searched,
        CursorScope scope,
        IEnumerable<Completion> values,
        CompletionSubject subject
    )
    {
        var receiver = new ScopeTypes(scope, subject.Catalog, subject.Module).Of(searched.Receiver);

        // 'ContainsKey' seeks a key of these types as it is given, by a parameter or a literal; 'map[…]' reads any.
        if (
            searched is { IsForKey: true, IsOfItem: false }
            && KeyOfColumn(receiver) is { IsText: false, IsInteger: false }
        )
        {
            values = values.Where(x => x.Kind == CompletionKind.Parameter);
        }

        if (receiver is ReceiverType.OfValue { Type: "String" })
        {
            return values.Where(x =>
                x.ValueType is not { } given
                || !TypeMap.TryMap(given, out _)
                || GoodbType.From(given).IsText
            );
        }

        var (key, element) = receiver switch
        {
            ReceiverType.OfValue { Type: var type }
                when ValueCollectionType.Of(type) is { } collection => (
                collection.Key,
                collection.Element
            ),
            ReceiverType.OfRows rows => (rows.Key, rows.Element),
            ReceiverType.OfReadValues read => (read.Key, read.Element),
            _ => (null, null),
        };

        var held = searched.IsForKey ? key : element;

        return held is null
            ? values
            : values.Where(x => x.ValueType is not { } given || MayBe(given, GoodbType.From(held)));
    }

    private static GoodbType? KeyOfColumn(ReceiverType? receiver) =>
        receiver is ReceiverType.OfValue { Type: var type }
        && ValueCollectionType.Of(type) is { Key: { } key }
            ? GoodbType.From(key)
            : null;

    // A name that is no value type, as that of a scalar, is left to the build.
    private static bool MayBe(string given, GoodbType held) =>
        !TypeMap.TryMap(given, out _) || GoodbType.From(given).ConvertsTo(held);
}
