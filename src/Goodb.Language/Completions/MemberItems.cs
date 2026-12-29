using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;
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
            ReceiverType.OfRows rows => (rows.Methods ?? MethodCatalog.OfCollection).Select(Method),
            ReceiverType.OfReadValues values => MethodCatalog
                .OfReadValues(values.IsMap)
                .Select(Method),
            ReceiverType.OfValue value => OfValue(value.Type),
            ReceiverType.OfRecord record => OfRecord(record.Record, subject),
            _ => [],
        };

    public static IEnumerable<Completion> Properties(
        CatalogEntity entity,
        CompletionSubject subject
    ) => OfProperties(entity.Model.Properties, subject);

    /// <summary>The value properties of an entity that hold a single value, excluding column value collections.</summary>
    public static IEnumerable<Completion> SingleValueProperties(
        CatalogEntity entity,
        CompletionSubject subject
    ) => OfProperties(entity.Model.Properties.Where(x => !x.IsValueCollection), subject);

    public static IEnumerable<Completion> References(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Of(entity.Model.References, subject);

    /// <summary>The to-one references of an entity, which alone back columns on its table.</summary>
    public static IEnumerable<Completion> ToOneReferences(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Of(EntityColumns.ToOne(entity.Model), subject);

    /// <summary>The to-one references whose target key is a single column, valid inside conditions.</summary>
    public static IEnumerable<Completion> SingleColumnReferences(
        CatalogEntity entity,
        CompletionSubject subject
    ) =>
        Of(
            EntityColumns
                .ToOne(entity.Model)
                .Where(x =>
                    !(
                        subject.Catalog.Target(entity, x) is { } target
                        && EntityColumns.HasCompositeKey(target.Model)
                    )
                ),
            subject
        );

    /// <summary>The references that lead to rows, which alone are on the way to what a query reads.</summary>
    public static IEnumerable<Completion> ReferencesToRows(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Of(entity.Model.References.Where(x => x.LeadsToRows), subject);

    private static IEnumerable<Completion> OfProperties(
        IEnumerable<PropertyModel> properties,
        CompletionSubject subject
    ) =>
        properties.Select(x => new Completion(x.Name, CompletionKind.Member)
        {
            Detail = x.IsNullable ? x.TypeName + "?" : x.TypeName,
            Documentation = subject.CommentOf(x.NameLocation),
            Rank = CompletionRank.Likely,
        });

    private static IEnumerable<Completion> Of(
        IEnumerable<ReferenceModel> references,
        CompletionSubject subject
    ) =>
        references.Select(x => new Completion(x.Name, CompletionKind.Reference)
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

    private static IEnumerable<Completion> OfRecord(
        RecordModel record,
        CompletionSubject subject
    ) =>
        record
            .InOrder()
            .Select(x => new Completion(x.Name, CompletionKind.Member)
            {
                Detail = x.Value is { } value
                    ? value.IsNullable
                        ? value.TypeName + "?"
                        : value.TypeName
                    : TypeOf(x.Reference!),
                Documentation = subject.CommentOf(x.Location),
                Rank = CompletionRank.Likely,
            });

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
