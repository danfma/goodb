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
            ReceiverType.OfReadValues values => MethodCatalog
                .OfReadValues(values.IsMap)
                .Select(Method),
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

    /// <summary>What leads from a row to rows, on the way to the collection that a query reads.</summary>
    public static IEnumerable<Completion> StepsToRows(
        ReceiverType? receiver,
        CompletionSubject subject
    ) =>
        receiver is ReceiverType.OfRow { Entity: var entity }
            ? References(entity, subject)
                .Where(x => entity.Model.References.Any(y => y.Name == x.Label && y.LeadsToRows))
            : [];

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

    private static Completion Method(MethodShape method) =>
        new(method.Name, method.IsProperty ? CompletionKind.Property : CompletionKind.Method)
        {
            Detail = method.Signature,
            Snippet = method.IsProperty ? null : method.Name + "($0)",
        };
}
