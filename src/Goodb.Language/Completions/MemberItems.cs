using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The members of an entity and the parts of a value, as items.</summary>
internal static class MemberItems
{
    public static IEnumerable<Completion> Of(ReceiverType? receiver, CompletionSubject subject) =>
        receiver switch
        {
            ReceiverType.OfRow row => Properties(row.Entity, subject)
                .Concat(References(row.Entity, subject))
                .Concat(Computed(row.Entity, subject)),
            ReceiverType.OfGroup group => OfNamedMembers(group.Keys),
            ReceiverType.OfGroupShape shape => OfNamedMembers(shape.Fields),
            ReceiverType.OfKey key => OfKey(key, subject),
            ReceiverType.OfValue value => MethodCatalog
                .PropertiesOf(value.Type)
                .Select(Property)
                .Concat(Computed(value.Type, value.Scalar, subject)),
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

    /// <summary>
    /// The references that a query selects by name: the to-one ones, and the values that are read from the rows of
    /// another entity.
    /// </summary>
    public static IEnumerable<Completion> SelectedReferences(
        CatalogEntity entity,
        CompletionSubject subject
    ) =>
        Of(
            entity.Model.References.Where(x =>
                x.Kind == ReferenceKind.Ref || x.Storage is { IsReadByRows: true }
            ),
            subject
        );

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

    /// <summary>
    /// The references that the path of a source goes on with: a collection, which ends it, and a to-one reference from
    /// which some path ends in one.
    /// </summary>
    public static IEnumerable<Completion> StepsToRows(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Of(entity.Model.References.Where(x => LeadsToCollection(entity, x, subject)), subject);

    /// <summary>The references and the collections of an entity that a <c>join</c> follows (120).</summary>
    public static IEnumerable<Completion> Joined(CatalogEntity entity, CompletionSubject subject) =>
        Of(
            entity.Model.References.Where(x => x is { Storage: null, CollectionTable: null }),
            subject
        );

    private static bool LeadsToCollection(
        CatalogEntity owner,
        ReferenceModel reference,
        CompletionSubject subject
    )
    {
        var seen = new HashSet<(string Module, string Name)>();
        var pending = new Queue<(CatalogEntity Owner, ReferenceModel Reference)>();
        pending.Enqueue((owner, reference));

        while (pending.Count > 0)
        {
            var (from, step) = pending.Dequeue();

            if (step.Kind != ReferenceKind.Ref)
            {
                if (step.LeadsToRows)
                {
                    return true;
                }

                continue;
            }

            if (
                subject.Catalog.Target(from, step) is not { } target
                // One without a key is reached only by what the reference names (ORM098).
                || !(step.HasExplicitKey || EntityColumns.HasIdentity(target.Model))
                || !seen.Add((target.Module, target.Model.Name))
            )
            {
                continue;
            }

            foreach (var next in target.Model.References)
            {
                pending.Enqueue((target, next));
            }
        }

        return false;
    }

    private static IEnumerable<Completion> OfProperties(
        IEnumerable<PropertyModel> properties,
        CompletionSubject subject
    ) =>
        properties.Select(x => new Completion(x.Name, CompletionKind.Member)
        {
            Detail = x.IsNullable ? x.TypeName + "?" : x.TypeName,
            ValueType = x.DslType,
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
                ValueType = x.Value?.DslType,
                Documentation = subject.CommentOf(x.Location),
                Rank = CompletionRank.Likely,
            });

    private static IEnumerable<Completion> OfKey(ReceiverType.OfKey key, CompletionSubject subject)
    {
        var keyNames = new HashSet<string>(
            key.Parts.Where(x => x.Path.Count > 0).Select(x => x.Path[0]),
            System.StringComparer.Ordinal
        );

        return OfProperties(
                key.Entity.Model.Properties.Where(x => keyNames.Contains(x.Name)),
                subject
            )
            .Concat(
                Of(
                    key.Entity.Model.References.Where(x =>
                        x.Kind == ReferenceKind.Ref && keyNames.Contains(x.Name)
                    ),
                    subject
                )
            );
    }

    /// <summary>
    /// Whether a path goes on from the member to a name of its own, as from <c>day</c> to <c>day.year</c> and from a
    /// reference to its members.
    /// </summary>
    public static bool GoesOn(Completion member, CompletionSubject subject)
    {
        if (member.Kind == CompletionKind.Property)
        {
            return MethodCatalog.MomentMember(member.Label) is { Part: MomentPart.Date };
        }

        return member.ValueType is not { } type
            || MethodCatalog.PropertiesOf(type).Count > 0
            || Computed(type, scalar: null, subject).Any();
    }

    private static IEnumerable<Completion> OfNamedMembers(
        IEnumerable<ReceiverType.NamedMember> members
    ) =>
        members.Select(x =>
        {
            var baseType = x.Type switch
            {
                ReceiverType.OfValue value => value.Type,
                ReceiverType.OfKey key => key.Entity.Model.Name,
                ReceiverType.OfRow row => row.Entity.Model.Name,
                ReceiverType.OfRecord record => record.Record.Name,
                _ => null,
            };

            return new Completion(x.Name, CompletionKind.Member)
            {
                Detail = baseType is not null && x.IsNullable ? baseType + "?" : baseType,
                ValueType = (x.Type as ReceiverType.OfValue)?.Type,
                Rank = CompletionRank.Likely,
            };
        });

    /// <summary>The members that the extensions of the project compute of a row of the entity (106).</summary>
    public static IEnumerable<Completion> Computed(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Computed(subject.Entities.Functions.Written.RowMembers.Of(entity), subject);

    /// <summary>Those of them that the table keeps in a column (116).</summary>
    public static IEnumerable<Completion> Kept(CatalogEntity entity, CompletionSubject subject) =>
        Computed(
            subject
                .Entities.Functions.Written.RowMembers.Of(entity)
                .Where(x => x.Function.Kept is not null),
            subject
        );

    // The members that the extensions of the project compute of a value (106).
    private static IEnumerable<Completion> Computed(
        string type,
        string? scalar,
        CompletionSubject subject
    ) =>
        Computed(
            subject.Entities.Functions.Written.Members.Of(GoodbType.From(type), scalar),
            subject
        );

    private static IEnumerable<Completion> Computed(
        IEnumerable<FunctionInModule> members,
        CompletionSubject subject
    )
    {
        var functions = subject.Entities.Functions.Written;

        return members.Select(x => new Completion(x.Function.MemberName, CompletionKind.Property)
        {
            Detail = TypeOf(functions.Judged(x)) + " (computed)",
            Documentation = subject.CommentOf(x.Function.Location),
        });
    }

    private static string TypeOf(FunctionJudgement member) =>
        member.ResultType is { } type ? type.Name + (member.ResultCanBeNull ? "?" : "") : "?";

    private static Completion Property(MethodShape property) =>
        new(property.Name, CompletionKind.Property) { Detail = property.Signature };
}
