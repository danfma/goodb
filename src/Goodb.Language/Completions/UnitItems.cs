using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written in the body of a query or of a mutation.</summary>
internal static class UnitItems
{
    public static IEnumerable<Completion> Words(IEnumerable<string> words) =>
        words.Select(x => new Completion(x, CompletionKind.Keyword)
        {
            Rank = x == "pick" ? CompletionRank.LastWord : CompletionRank.Word,
        });

    public static IEnumerable<Completion> JsonCast(
        ExpectedJsonCast expected,
        CompletionSubject subject
    )
    {
        var (root, _) = expected.Item.UnwrapChain();
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        return types.Of(root) is ReceiverType.OfValue { Type: "Json" }
            ? [new Completion("as", CompletionKind.Keyword) { Rank = CompletionRank.Likely }]
            : [];
    }

    /// <summary>What may name a time zone after <c>in zone</c> (093).</summary>
    public static IEnumerable<Completion> TimeZones(
        ExpectedTimeZone expected,
        CompletionSubject subject
    ) =>
        Values(new ExpectedValue(expected.Scope, OpensQuery: false) { IsNameOnly = true }, subject)
            .Where(x => x.Kind != CompletionKind.Parameter || x.ValueType == "String")
            .Concat(
                expected.Scope.HasSession
                    ? SessionItems.Of(
                        new ExpectedSessionValue(IsAfterPrefix: false) { TargetType = "String" },
                        subject
                    )
                    : []
            );

    public static IEnumerable<Completion> JsonValueTypes() =>
        Expressions.JsonValueTypes.All.Select(x => new Completion(x, CompletionKind.ValueType)
        {
            Detail = "value type",
        });

    /// <summary>
    /// The types that the value may be cast to (092): for one of a scalar its base alone, and every type for a value that
    /// is not known.
    /// </summary>
    public static IEnumerable<Completion> CastTypes(
        ExpectedCastType expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);
        var held = types.Of(expected.Value) as ReceiverType.OfValue;

        if (held is { Scalar: not null })
        {
            return [CastType(held.Type)];
        }

        var values = ValueCasts.Targets.Where(x =>
            held is null
            || (
                x != held.Type
                && ValueCasts.Refusal(GoodbType.From(held.Type), GoodbType.From(x)) is null
            )
        );

        var scalars = subject.Names.Scalars.Where(x => held is null || x.Base == held.Type);

        return values
            .Select(CastType)
            .Concat(
                scalars.Select(x => new Completion(x.Name, CompletionKind.Scalar)
                {
                    Detail = "scalar",
                })
            );
    }

    private static Completion CastType(string name) =>
        new(name, CompletionKind.ValueType) { Detail = "value type" };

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

        if (IsAddedToAnInstant(expected, subject))
        {
            return FunctionItems.OfTheLanguage(subject, x => x.Duration is not null);
        }

        var names = NamesOf(expected, subject);

        // A side of a comparison is not itself what is assigned.
        var isRequired =
            expected.ComparedWith is null && IsRequired(expected.AssignedTo, scope, subject);

        var expectedType = expected.ComparedWith is { } compared
            ? new ScopeTypes(scope, subject.Catalog, subject.Module).ValueTypeOf(compared)
            : TypeOf(expected.AssignedTo, scope, subject);

        // One that may be missing is no value of a required member (052), unless '??' supplies a fallback, and an
        // instant and a wall-clock time are no values of each other (ORM048).
        var given = scope.Parameters.Where(x =>
            (!(isRequired || expected.RefusesMissing) || expected.IsCoalesced || !x.MayBeMissing)
            // A record is tested by a member of it.
            && (!expected.IsTestedForNull || x.MayBeMissing || x.Record is not null)
            && (expectedType is null || !ValueComparison.Mixes(expectedType, x.DslType))
            && !(expected.IsGivenAlone && IsNamedAsMember(x.Name, scope, subject))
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

        // What is the same for every row neither orders nor picks them.
        if (expected.VariesByRow)
        {
            return names
                .Concat(FunctionItems.FunctionsThatVaryByRow(subject))
                .Concat(Aggregates(expected));
        }

        // 'in' takes a list, or a member that a name starts.
        if (expected.IsCollectionOnly)
        {
            var lists = parameters.Where(x => IsCollection(scope, x.Label));

            var isInstant =
                expected.SoughtBefore is { } sought
                && new ScopeTypes(scope, subject.Catalog, subject.Module).Of(sought)
                    is ReceiverType.OfValue { Type: "DateTime" };

            return names
                .Concat(lists)
                .Concat(isInstant ? [new Completion("zone", CompletionKind.Keyword)] : []);
        }

        var functions = !expected.IsNameOnly
            ? WithoutOtherTime(
                FunctionItems
                    .Functions(subject.Module, subject)
                    .Concat(FunctionItems.QualifiedFunctions(subject))
                    .Concat(Aggregates(expected))
                    .Concat(
                        FunctionItems.OfTheLanguage(
                            subject,
                            x =>
                                x.Duration is null
                                && (!expected.IsTestedForNull || x == LanguageFunctions.Length)
                        )
                    )
                    .Concat(expected.IsTestedForNull ? [] : SessionValues(expected, subject)),
                expectedType
            )
            : [];

        var words = expected.OpensQuery
            ? new[] { new Completion("from", CompletionKind.Keyword) }
            : [];

        var values = names.Concat(parameters).Concat(bindings).Concat(functions).Concat(words);

        return expected.SoughtIn is { } searched ? SoughtItems.In(searched, scope, values, subject)
            : expected.ArgumentType is { } taken ? values.Where(x => IsTakenAs(taken, x.ValueType))
            : values;
    }

    // Nothing else is taken there (126), and a duration is taken nowhere else.
    private static bool IsAddedToAnInstant(ExpectedValue expected, CompletionSubject subject)
    {
        var type =
            expected.AddedTo is { } instant
                ? (
                    new ScopeTypes(expected.Scope, subject.Catalog, subject.Module).Of(instant)
                    as ReceiverType.OfValue
                )?.Type
            : expected.AssignedTo
                is { WholeBy: AssignmentOperator.Add or AssignmentOperator.Subtract } assigned
                ? TypeOf(assigned, expected.Scope, subject)
            : null;

        return type is "DateTime" or "LocalDateTime";
    }

    private static bool IsNamedAsMember(
        string parameter,
        CursorScope scope,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(scope, subject.Catalog, subject.Module);

        return scope
            .Names.Select(types.OfName)
            .OfType<ReceiverType.OfRow>()
            .Any(x => subject.Catalog.HasMemberOrComputed(x.Entity, parameter));
    }

    // A value whose type is not known, as a row whose member may be meant, is left to the build. What is true or false may
    // be the condition of a '? :' that gives the type.
    private static bool IsTakenAs(string taken, string? given) =>
        given is null or "Bool"
        || !TypeMap.TryMap(given, out _)
        || taken.Split([" | "], System.StringSplitOptions.None).Contains(given)
        || HasPartOf(taken, given);

    // What begins with it gives the type: 'local.date', and '(at in zone tz).date' for an instant (109). Only a function of
    // the language says what its argument takes.
    private static bool HasPartOf(string taken, string given) =>
        taken is "Date" or "Time" && given is "DateTime" or "LocalDateTime";

    // What the session gives, which is never missing.
    private static IEnumerable<Completion> SessionValues(
        ExpectedValue expected,
        CompletionSubject subject
    ) =>
        expected is { HasSession: true, Scope.HasSession: true }
            ? SessionItems.Of(new ExpectedSessionValue(IsAfterPrefix: false), subject)
            : [];

    // A group is no value, and each of its keys is one.
    private static IEnumerable<Completion> NamesOf(
        ExpectedValue expected,
        CompletionSubject subject
    ) =>
        expected.Scope.Names.SelectMany(x =>
            x.Origin == NameOrigin.Group && !expected.StartsPath
                ? KeysOf(x, expected, subject)
                : [TypedNameOf(x, expected, subject)]
        );

    // The type is sought only where the argument of a function asks for one (105).
    private static Completion TypedNameOf(
        ScopedName name,
        ExpectedValue expected,
        CompletionSubject subject
    ) =>
        expected.ArgumentType is not null
        && new ScopeTypes(expected.Scope, subject.Catalog, subject.Module).OfName(name)
            is ReceiverType.OfValue { Type: var type }
            ? NameOf(name) with
            {
                ValueType = type,
            }
            : NameOf(name);

    private static IEnumerable<Completion> KeysOf(
        ScopedName group,
        ExpectedValue expected,
        CompletionSubject subject
    ) =>
        MemberItems
            .Of(
                new ScopeTypes(expected.Scope, subject.Catalog, subject.Module).OfName(group),
                subject
            )
            .Where(x => !expected.Taken.Contains(x.Label) || MemberItems.GoesOn(x, subject))
            .Select(x =>
                x with
                {
                    Label = $"{group.Text}.{x.Label}",
                    Rank = CompletionRank.Likely,
                }
            );

    /// <summary>What may stand inside the parentheses of an aggregate function (087).</summary>
    public static IEnumerable<Completion> AggregateArguments(
        ExpectedAggregateArgument expected,
        CompletionSubject subject
    )
    {
        var items = new List<Completion>();
        var shape = AggregateFunctions.ShapeOf(expected.Kind);
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        if (!expected.AllowsQuery)
        {
            if (shape.AcceptsColumnValues)
            {
                items.AddRange(ColumnValueCollections(expected.Scope, types, subject));
            }

            return items;
        }

        items.Add(new Completion("from", CompletionKind.Keyword) { Rank = CompletionRank.Likely });

        if (expected.IsQueryAlone)
        {
            return items;
        }

        if (shape.AcceptsBareCollection)
        {
            items.AddRange(GroupsInScope(expected.Scope));

            items.AddRange(
                CollectionsOfRows(expected.Scope, types, subject, includeTablesAndValues: true)
            );

            if (shape.AcceptsColumnValues)
            {
                items.AddRange(ColumnValueCollections(expected.Scope, types, subject));
            }

            items.AddRange(LetCollections(expected.Scope, types, expected.Kind));
        }
        else
        {
            items.AddRange(ReadValueCollections(expected.Scope, types, subject, expected.Kind));
            items.AddRange(LetCollections(expected.Scope, types, expected.Kind));

            if (shape.AcceptsEach)
            {
                items.AddRange(
                    EachItems.Collections(expected.Scope, expected.Kind, types, subject)
                );
            }
        }

        return items;
    }

    private static IEnumerable<Completion> Aggregates(ExpectedValue expected) =>
        AggregateFunctions
            .All.Where(x =>
                expected.AllowsAggregates || expected.AggregatesOfWrite.Contains(x.Kind)
            )
            .Select(x => new Completion(x.Name, CompletionKind.Function)
            {
                Detail = x.Detail,
                Documentation = x.Summary,
                Snippet = x.Name + "($0)",
                ValueType = x.Result?.Name,
            });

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
            ? AssignedValueValidator.TypeOf(
                assigned.Member,
                assigned.PartPath,
                row,
                subject.Catalog
            )
            : null;

    /// <summary>
    /// Without what is known to be of the other kind of time than the type: an instant and a wall-clock time are no
    /// values of each other, and are not compared (ORM048).
    /// </summary>
    public static IEnumerable<Completion> WithoutOtherTime(
        IEnumerable<Completion> items,
        string? type
    ) =>
        type is null
            ? items
            : items.Where(x => x.ValueType is not { } given || !ValueComparison.Mixes(type, given));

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
        var queries = QueriesNamed(expected.Scope);

        if (expected.IsOfQueries)
        {
            return queries;
        }

        if (expected.IsRefreshed)
        {
            return subject
                .Entities.VisibleFrom(subject.Module)
                .Where(x => x.Model.View is { IsMaterialized: true })
                .Select(x => TypeItems.Of(x, subject));
        }

        var entities = subject
            .Entities.VisibleFrom(subject.Module)
            .Where(x => !expected.IsWritten || !x.Model.IsView)
            .Select(x => TypeItems.Of(x, subject));

        var aliases = subject
            .Names.Aliases.Where(x => x.IsEntity && !(expected.IsWritten && IsOfAView(x, subject)))
            .Select(x => new Completion(x.Name, CompletionKind.Alias)
            {
                Detail = "alias = " + x.Type!.Name,
            });

        var sources = entities.Concat(aliases);

        if (!expected.IsNested && !expected.IsJoined)
        {
            return sources.Concat(queries);
        }

        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        if (expected.IsJoined)
        {
            return sources.Concat(JoinedOfRows(expected.Scope, types, subject));
        }

        var rowCollections = CollectionsOfRows(
            expected.Scope,
            types,
            subject,
            includeTablesAndValues: expected.IsAggregate
        );

        if (!expected.IsAggregate)
        {
            return sources.Concat(rowCollections).Concat(queries);
        }

        return sources
            .Concat(GroupsInScope(expected.Scope))
            .Concat(rowCollections)
            .Concat(LetCollections(expected.Scope, types));
    }

    private static bool IsOfAView(ModuleAlias alias, CompletionSubject subject) =>
        subject.Entities.Meant(alias.Type!.Name, subject.Module) is { Model.IsView: true };

    // The queries that a 'let' named, which a source is made of (098).
    private static IEnumerable<Completion> QueriesNamed(CursorScope scope) =>
        scope
            .Names.Where(x => x is { Origin: NameOrigin.Let, Value.Unwrapped: SubqueryExpression })
            .Select(x => new Completion(x.Text, CompletionKind.Let)
            {
                Rank = CompletionRank.Likely,
            });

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
                : references.Select(x => WithKey(x, entity, types, subject.Catalog));

        return MemberItems
            .Properties(entity, subject)
            .Concat(shaped)
            .Concat(expected.IsAlone ? [] : MemberItems.Computed(entity, subject))
            .Where(x => !expected.Written.Contains(x.Label));
    }

    // With the key of the entity that it refers to, which is the least that says which one it is, or, for a Set, with the
    // key that tells its elements apart (034).
    // A collection of values (047, 048) is selected by its name alone, never by the key of its backing table.
    private static Completion WithKey(
        Completion reference,
        CatalogEntity holder,
        ScopeTypes types,
        EntityCatalog catalog
    )
    {
        var declared = holder.Model.References.FirstOrDefault(x => x.Name == reference.Label);

        if (declared is { CollectionTable: not null } or { Storage.IsReadByRows: true })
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

        var members =
            declared is { Kind: ReferenceKind.Set }
            && ElementKeyPath.Of(declared, referred, catalog) is { } paths
                ? SetShapeRules.LeftOut(paths, new([]))
                : EntityColumns.KeyMemberNames(referred.Model);

        var key = string.Join("; ", members);
        // The first '}' ends a placeholder, so a key with a shape inside is written before the stop.
        var stop = key.Contains('}') ? key + "$0" : $"${{0:{key}}}";

        return key.Length == 0
            ? reference
            : reference with
            {
                Written = $"{reference.Label}: {{ {key} }}",
                Snippet = $"{reference.Label}: {{ {stop} }}",
            };
    }

    private static IEnumerable<Completion> JoinedOfRows(
        CursorScope scope,
        ScopeTypes types,
        CompletionSubject subject
    ) =>
        RowsInScope(scope, types)
            .SelectMany(x =>
                MemberItems
                    .Joined(x.Entity, subject)
                    .Select(item =>
                        item with
                        {
                            Label = $"{x.Row.Text}.{item.Label}",
                            Rank = CompletionRank.Likely,
                        }
                    )
            );

    private static IEnumerable<Completion> CollectionsOfRows(
        CursorScope scope,
        ScopeTypes types,
        CompletionSubject subject,
        bool includeTablesAndValues = false
    )
    {
        foreach (var (row, entity) in RowsInScope(scope, types))
        {
            var references = includeTablesAndValues
                ? MemberItems.References(entity, subject)
                : MemberItems.ReferencesToRows(entity, subject);

            foreach (var reference in references)
            {
                if (IsCollection(entity, reference.Label, includeTablesAndValues))
                {
                    yield return reference with
                    {
                        Label = row.Text + (row.MayHaveNoRow ? "?." : ".") + reference.Label,
                        Rank = CompletionRank.Likely,
                    };
                }
            }

            if (!row.MayHaveNoRow)
            {
                foreach (var beyond in CollectionsBeyond(entity, subject, includeTablesAndValues))
                {
                    yield return beyond with
                    {
                        Label = $"{row.Text}.{beyond.Label}",
                    };
                }
            }
        }
    }

    // Those of a row that the row always refers to, as 'owner.items' of an item.
    private static IEnumerable<Completion> CollectionsBeyond(
        CatalogEntity entity,
        CompletionSubject subject,
        bool includeTablesAndValues
    )
    {
        foreach (var hop in EntityColumns.ToOne(entity.Model).Where(x => x.IsRequired))
        {
            if (subject.Catalog.Target(entity, hop) is not { } target)
            {
                continue;
            }

            foreach (var reference in MemberItems.References(target, subject))
            {
                if (IsCollection(target, reference.Label, includeTablesAndValues))
                {
                    yield return reference with
                    {
                        Label = $"{hop.Name}.{reference.Label}",
                    };
                }
            }
        }
    }

    private static IEnumerable<Completion> ReadValueCollections(
        CursorScope scope,
        ScopeTypes types,
        CompletionSubject subject,
        AggregateKind kind
    )
    {
        foreach (var (row, entity) in RowsInScope(scope, types))
        {
            foreach (var reference in MemberItems.References(entity, subject))
            {
                if (
                    entity.Model.References.Any(x =>
                        x.Name == reference.Label
                        && x.Storage is EntityMemberStorage values
                        && AcceptsElementType(kind, values.ElementType)
                    )
                )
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

    private static IEnumerable<Completion> ColumnValueCollections(
        CursorScope scope,
        ScopeTypes types,
        CompletionSubject subject
    )
    {
        foreach (var (row, entity) in RowsInScope(scope, types))
        {
            foreach (var property in entity.Model.Properties.Where(x => x.IsValueCollection))
            {
                yield return new Completion(
                    row.Text + (row.MayHaveNoRow ? "?." : ".") + property.Name,
                    CompletionKind.Member
                )
                {
                    Detail = property.TypeName,
                    Documentation = subject.CommentOf(property.NameLocation),
                    Rank = CompletionRank.Likely,
                };
            }
        }
    }

    private static IEnumerable<(ScopedName Row, CatalogEntity Entity)> RowsInScope(
        CursorScope scope,
        ScopeTypes types
    )
    {
        foreach (var row in scope.Names.Where(x => x.Origin == NameOrigin.Row))
        {
            if (types.RowOf(row.Text) is { } entity)
            {
                yield return (row, entity);
            }
        }
    }

    private static IEnumerable<Completion> LetCollections(
        CursorScope scope,
        ScopeTypes types,
        AggregateKind? kind = null
    )
    {
        var shape = kind is { } aggregateKind ? AggregateFunctions.ShapeOf(aggregateKind) : null;

        foreach (var name in scope.Names.Where(x => x.Origin == NameOrigin.Let))
        {
            var resolved = name.Value is { } value ? types.Of(value) : null;

            var isAccepted =
                shape is null ? resolved is ReceiverType.OfRows or ReceiverType.OfReadValues
                : shape.AcceptsBareCollection
                    ? resolved is ReceiverType.OfRows or ReceiverType.OfReadValues
                        || (
                            shape.AcceptsColumnValues
                            && resolved is ReceiverType.OfValue { Type: var type }
                            && ValueCollectionType.Of(type) is not null
                        )
                : ScopeTypes.AggregatableValueOf(resolved) is { } element
                    && AcceptsElementType(shape.Kind, element);

            if (isAccepted)
            {
                yield return NameOf(name);
            }
        }
    }

    private static bool AcceptsElementType(AggregateKind kind, string typeName) =>
        !string.IsNullOrWhiteSpace(typeName)
        && AggregateFunctions.Accepts(kind, GoodbType.From(typeName));

    private static bool IsCollection(
        CatalogEntity entity,
        string reference,
        bool includeTablesAndValues = false
    ) =>
        entity.Model.References.Any(x =>
            x.Name == reference
            && x.Kind != ReferenceKind.Ref
            && (includeTablesAndValues || x.CollectionTable is null)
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
            NameOrigin.Let => CompletionKind.Let,
            _ => CompletionKind.Row,
        };

    private static IEnumerable<Completion> GroupsInScope(CursorScope scope) =>
        scope.Names.Where(x => x.Origin == NameOrigin.Group).Select(NameOf);

    public static string DetailOf(NameOrigin origin) =>
        origin switch
        {
            NameOrigin.Let => "let",
            NameOrigin.Item => "item",
            NameOrigin.Group => "group",
            _ => "row",
        };
}
