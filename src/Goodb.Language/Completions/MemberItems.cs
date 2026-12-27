using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The members of an entity and the methods of a value or a collection, as items.</summary>
internal static class MemberItems
{
    public static IEnumerable<Completion> Of(ReceiverType? receiver, CompletionSubject subject) =>
        receiver switch
        {
            ReceiverType.OfRow row => Properties(row.Entity, subject)
                .Concat(References(row.Entity, subject)),
            ReceiverType.OfRows => MethodCatalog.OfCollection.Select(Method),
            ReceiverType.OfReadValues values => OfReadValues(values.IsMap).Select(Method),
            ReceiverType.OfValue value => OfValue(value.Type),
            _ => [],
        };

    public static IEnumerable<Completion> Properties(
        CatalogEntity entity,
        CompletionSubject subject
    ) =>
        entity.Model.Properties.Select(x => new Completion(x.Name, CompletionKind.Member)
        {
            Detail = x.IsNullable ? x.TypeName + "?" : x.TypeName,
            Documentation = subject.CommentOf(x.NameLocation),
            Rank = CompletionRank.Likely,
        });

    public static IEnumerable<Completion> References(
        CatalogEntity entity,
        CompletionSubject subject
    ) =>
        entity.Model.References.Select(x => new Completion(x.Name, CompletionKind.Reference)
        {
            Detail = TypeOf(x),
            Documentation = subject.CommentOf(x.NameLocation),
        });

    private static string TypeOf(ReferenceModel reference) =>
        reference.Kind switch
        {
            ReferenceKind.Ref => reference.IsRequired
                ? reference.TypeName
                : reference.TypeName + "?",
            ReferenceKind.Map => $"Map<{reference.KeyType}, {reference.TypeName}>",
            var kind => $"{kind}<{reference.TypeName}>",
        };

    private static IEnumerable<Completion> OfValue(string type)
    {
        if (ValueCollectionType.Of(type) is { } collection)
        {
            return MethodCatalog.OfValues(collection.IsMap).Select(Method);
        }

        return type == "String" ? MethodCatalog.OfText.Select(Method)
            : type == "Bytes" ? MethodCatalog.OfBinary.Select(Method)
            : [];
    }

    // A collection of values that an entity holds (047) is searched as a column of them, and aggregated as rows are.
    private static IEnumerable<MethodShape> OfReadValues(bool isMap) =>
        MethodCatalog
            .OfValues(isMap)
            .Where(x => x.Name != MethodCatalog.Count)
            .Concat(MethodCatalog.OfCollection);

    private static Completion Method(MethodShape method) =>
        new(method.Name, method.IsProperty ? CompletionKind.Property : CompletionKind.Method)
        {
            Detail = method.Signature,
            Snippet = method.IsProperty ? null : method.Name + "($0)",
        };
}
