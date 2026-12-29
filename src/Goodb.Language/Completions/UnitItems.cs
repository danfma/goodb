using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written in the body of a query or of a mutation.</summary>
internal static class UnitItems
{
    public static IEnumerable<Completion> Words(IEnumerable<string> words) =>
        words.Select(x => new Completion(x, CompletionKind.Keyword) { Rank = CompletionRank.Word });

    public static IEnumerable<Completion> RecordLists(ExpectedRecordList expected) =>
        expected.Lists.Select(x => new Completion(x.Name, CompletionKind.Parameter)
        {
            Detail = $"List<{x.DslType}>",
            Rank = CompletionRank.Likely,
        });

    public static IEnumerable<Completion> ArgumentLabel(ExpectedArgumentLabel expected) =>
        [new(expected.Label, CompletionKind.Option) { Written = expected.Label + ": " }];

    public static IEnumerable<Completion> AtomicModes() =>
        new[] { AtomicModeWords.Transaction, AtomicModeWords.Checkpoint }.Select(
            x => new Completion(x, CompletionKind.Option) { Written = $"\"{x}\"" }
        );

    public static IEnumerable<Completion> Values(ExpectedValue expected, CompletionSubject subject)
    {
        var scope = expected.Scope;
        var names = scope.Names.Select(NameOf);

        var isRequired = IsRequired(expected.AssignedTo, scope, subject);

        var assignedType = TypeOf(expected.AssignedTo, scope, subject);

        // One that may be missing is no value of a required member (052), and an instant and a wall-clock time are no
        // values of each other (ORM048).
        var given = scope.Parameters.Where(x =>
            (!isRequired || !x.MayBeMissing)
            && (assignedType is null || !ValueComparison.Mixes(assignedType, x.DslType))
        );

        var parameters = given.Select(x => new Completion(x.Name, CompletionKind.Parameter)
        {
            Detail = x.IsList ? $"List<{x.DslType}>" : x.DslType,
            ValueType = x.IsList ? null : x.DslType,
            Rank = CompletionRank.Likely,
        });

        var bindings = scope.Bindings.Select(x => new Completion(x, CompletionKind.Binding)
        {
            Detail = "with",
        });

        if (expected.IsParameterOnly)
        {
            return parameters;
        }

        // An item of a collection of records, and the collection, is a parameter of that record and nothing else (048).
        if (HeldBy(expected.AssignedTo, scope, subject) is { } record)
        {
            return parameters.Where(x => HoldsRecord(scope, x.Label, record, subject));
        }

        // 'in' takes a list, or a member that a name starts.
        if (expected.IsCollectionOnly)
        {
            var lists = parameters.Where(x => IsCollection(scope, x.Label));

            return names.Concat(lists).Concat(bindings);
        }

        var functions = !expected.IsNameOnly
            ? FunctionItems
                .Functions(subject.Module, subject)
                .Concat(FunctionItems.QualifiedFunctions(subject))
                .Append(FunctionItems.LibraryCall())
                .Concat(SessionItems.Of(new ExpectedSessionValue(IsAfterPrefix: false), subject))
            : [];

        var words = expected.OpensQuery
            ? new[] { new Completion("from", CompletionKind.Keyword) }
            : [];

        var values = names.Concat(parameters).Concat(bindings).Concat(functions).Concat(words);

        return expected.SoughtIn is { } searched
            ? SoughtItems.In(searched, scope, values, subject)
            : values;
    }

    private static bool IsRequired(
        AssignedMember? assigned,
        CursorScope scope,
        CompletionSubject subject
    ) =>
        assigned is not null
        && new ScopeTypes(scope, subject.Catalog, subject.Module).RowOf(assigned.Alias) is { } row
        && row.Model.Requires(assigned.Member);

    // The type of what is assigned: of the member, or of the key that a reference holds.
    private static string? TypeOf(
        AssignedMember? assigned,
        CursorScope scope,
        CompletionSubject subject
    ) =>
        assigned is not null
        && new ScopeTypes(scope, subject.Catalog, subject.Module).RowOf(assigned.Alias) is { } row
            ? AssignedValueValidator.TypeOf(assigned.Member, row, subject.Catalog)
            : null;

    // The C# record of the items of the collection that is written, where they are of one.
    private static string? HeldBy(
        AssignedMember? assigned,
        CursorScope scope,
        CompletionSubject subject
    ) =>
        assigned is not null
        && new ScopeTypes(scope, subject.Catalog, subject.Module).RowOf(assigned.Alias) is { } row
            ? row
                .Model.References.FirstOrDefault(x =>
                    x.Name == assigned.Member
                    && !(assigned.IsTakenAway && x.Kind == ReferenceKind.Map)
                )
                ?.CollectionTable?.ItemRecord
            : null;

    private static bool HoldsRecord(
        CursorScope scope,
        string parameter,
        string record,
        CompletionSubject subject
    ) =>
        scope.Parameters.FirstOrDefault(x => x.Name == parameter)?.Record is { } written
        && subject.Entities.Record(subject.Module, written)?.TypeName == record;

    private static bool IsCollection(CursorScope scope, string parameter) =>
        scope.Parameters.Any(x =>
            x.Name == parameter && (x.IsList || ValueCollectionType.Of(x.DslType) is not null)
        );

    public static IEnumerable<Completion> Sources(
        ExpectedSource expected,
        CompletionSubject subject
    )
    {
        var entities = subject
            .Entities.VisibleFrom(subject.Module)
            .Select(x => TypeItems.Of(x, subject));

        var aliases = subject
            .Names.Aliases.Where(x => x.IsEntity)
            .Select(x => new Completion(x.Name, CompletionKind.Alias)
            {
                Detail = "alias = " + x.Type!.Name,
            });

        return entities
            .Concat(aliases)
            .Concat(expected.IsNested ? CollectionsOfRows(expected.Scope, subject) : []);
    }

    public static IEnumerable<Completion> ShapeMembers(
        ExpectedShapeMember expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);
        // The shape of an item starts at what the item is, and that of a row at its alias.
        var entity = expected.Item is { } item
            ? (types.Of(item) as ReceiverType.OfRow)?.Entity
            : types.RowOf(expected.Path[0]);

        var isOfElements = expected.IsOfElements;

        foreach (var member in expected.Path.Skip(expected.Item is null ? 1 : 0))
        {
            var reached = entity is null
                ? null
                : types.MemberOf(new ReceiverType.OfRow(entity), member);

            isOfElements |= reached is ReceiverType.OfRows;
            entity = reached switch
            {
                ReceiverType.OfRow row => row.Entity,
                ReceiverType.OfRows rows => rows.Entity,
                _ => null,
            };
        }

        if (entity is null)
        {
            return [];
        }

        // A collection is not selected inside the elements of another one (ORM037).
        var references = MemberItems
            .References(entity, subject)
            .Where(x => !isOfElements || !IsCollection(entity, x.Label));

        // A reference is taken with what of it is taken, save where one member of each element is named.
        var shaped =
            expected.IsOpened || expected.IsAlone
                ? references
                : references.Select(x => WithKey(x, entity, types));

        return MemberItems
            .Properties(entity, subject)
            .Concat(shaped)
            .Where(x => !expected.Written.Contains(x.Label));
    }

    // With the key of the entity that it refers to, which is the least that says which one it is.
    // A collection of values (047, 048) is selected by its name alone, never by the key of its backing table.
    private static Completion WithKey(Completion reference, CatalogEntity holder, ScopeTypes types)
    {
        if (
            holder.Model.References.FirstOrDefault(x => x.Name == reference.Label)
            is { CollectionTable: not null }
                or { Storage.IsReadByRows: true }
        )
        {
            return reference;
        }

        var referred = types.MemberOf(new ReceiverType.OfRow(holder), reference.Label) switch
        {
            ReceiverType.OfRow row => row.Entity,
            ReceiverType.OfRows rows => rows.Entity,
            _ => null,
        };

        if (referred is null)
        {
            return reference;
        }

        var key = string.Join(", ", EntityColumns.KeyMemberNames(referred.Model));

        return key.Length == 0
            ? reference
            : reference with
            {
                Written = $"{reference.Label}: {{ {key} }}",
                Snippet = $"{reference.Label}: {{ ${{0:{key}}} }}",
            };
    }

    private static IEnumerable<Completion> CollectionsOfRows(
        CursorScope scope,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(scope, subject.Catalog, subject.Module);

        foreach (var row in scope.Names.Where(x => x.Origin == NameOrigin.Row))
        {
            if (types.RowOf(row.Text) is not { } entity)
            {
                continue;
            }

            foreach (var reference in MemberItems.ReferencesToRows(entity, subject))
            {
                if (IsCollection(entity, reference.Label))
                {
                    yield return reference with
                    {
                        Label = row.Text + (row.MayHaveNoRow ? "?." : ".") + reference.Label,
                        Rank = CompletionRank.Likely,
                    };
                }
            }
        }
    }

    private static bool IsCollection(CatalogEntity entity, string reference) =>
        entity.Model.References.Any(x =>
            // The table of a collection (048) is no source of a query.
            x.Name == reference
            && x.Kind != ReferenceKind.Ref
            && x.CollectionTable is null
        );

    // A name of the unit has no comment of its own, and finding that out would read every unit of the file.
    public static Completion NameOf(ScopedName name) =>
        new(name.Text, KindOf(name.Origin))
        {
            Detail = name.Entity ?? DetailOf(name.Origin),
            Rank = CompletionRank.Likely,
        };

    public static CompletionKind KindOf(NameOrigin origin) =>
        origin switch
        {
            NameOrigin.Row => CompletionKind.Row,
            NameOrigin.Let => CompletionKind.Let,
            NameOrigin.Item => CompletionKind.Row,
            _ => CompletionKind.Lambda,
        };

    public static string DetailOf(NameOrigin origin) =>
        origin switch
        {
            NameOrigin.Let => "let",
            NameOrigin.Item => "item",
            _ => "lambda",
        };
}
