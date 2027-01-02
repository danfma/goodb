using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// What the names in scope are, and what is reached from them: enough of the types of expressions to say what may follow
/// <c>value.</c> in a text that does not parse, where no unit has a plan.
/// </summary>
internal sealed partial class ScopeTypes(
    CursorScope scope,
    EntityCatalog entities,
    string module,
    HashSet<string>? activeLets = null,
    int depth = 0
)
{
    // Each name may be made of the names before it, and no text is followed further than an expression may be high.
    private const int MaxDepth = ExpressionParser.MaxHeight;

    // A 'let' is used as often as it is written, and each use would follow every name that it is made of again.
    private readonly Dictionary<string, ReceiverType?> _lets = new(System.StringComparer.Ordinal);

    // Lets currently being resolved across outer and nested scopes, to stop cycles through subqueries.
    private readonly HashSet<string> _activeLets =
        activeLets ?? new HashSet<string>(System.StringComparer.Ordinal);

    private int _depth = depth;

    public CatalogEntity? RowOf(string alias) =>
        scope.Names.LastOrDefault(x => x.Text == alias) is { } name
            ? (OfName(name) as ReceiverType.OfRow)?.Entity
            : null;

    public ReceiverType? Of(Expression expression)
    {
        if (_depth == MaxDepth)
        {
            return null;
        }

        _depth++;
        var type = OfExpression(expression);
        _depth--;

        return type;
    }

    /// <summary>The type of one value, or null for what is none and for what is not known.</summary>
    public string? ValueTypeOf(Expression? expression) =>
        expression is not null && Of(expression) is ReceiverType.OfValue value ? value.Type : null;

    /// <summary>What a member of a row is, or of the one that each of the rows before it reaches.</summary>
    public ReceiverType? MemberOf(ReceiverType? receiver, string member)
    {
        if (receiver is ReceiverType.OfGroup group)
        {
            return group.Keys.FirstOrDefault(x => x.Name == member)?.Type;
        }

        if (receiver is ReceiverType.OfGroupShape shape)
        {
            return shape.Fields.FirstOrDefault(x => x.Name == member)?.Type;
        }

        if (receiver is ReceiverType.OfKey key)
        {
            return KeyMemberOf(key, member);
        }

        if (receiver is ReceiverType.OfValue value)
        {
            return PropertyOf(value, member);
        }

        if (receiver is not ReceiverType.OfRow { Entity: var entity })
        {
            return null;
        }

        if (entity.Model.Properties.FirstOrDefault(x => x.Name == member) is { } property)
        {
            return new ReceiverType.OfValue(property.DslType) { Scalar = property.Scalar };
        }

        if (entity.Model.References.FirstOrDefault(x => x.Name == member) is not { } reference)
        {
            return ComputedOf(entity, member) is { ResultType: { } type }
                ? new ReceiverType.OfValue(type.Name)
                : null;
        }

        // The values that an entity holds (047) are no rows: they have no members.
        if (reference.Storage is EntityMemberStorage values)
        {
            return new ReceiverType.OfReadValues(
                values.ElementType,
                reference.Kind == ReferenceKind.Map
            )
            {
                Key = reference.KeyType,
            };
        }

        var target = entities.Target(entity, reference);

        return reference.CollectionTable is not null
                ? new ReceiverType.OfRows(target)
                {
                    Key = reference.KeyType,
                    Element = reference.CollectionTable.Record is null
                        ? TypeOfMember(target, CollectionTables.Value)
                        : null,
                }
            : reference.Kind != ReferenceKind.Ref
                ? new ReceiverType.OfRows(target) { Key = reference.KeyType }
            : target is null ? null
            : new ReceiverType.OfRow(target, reference, entity);
    }

    // What an extension (106) computes of a row by the name, if any.
    private FunctionJudgement? ComputedOf(CatalogEntity entity, string member)
    {
        var functions = entities.Functions.Written;

        return functions.RowMembers.Find(entity, member) is { } computed
            ? functions.Judged(computed)
            : null;
    }

    private ReceiverType.OfValue? PropertyOf(ReceiverType.OfValue value, string member)
    {
        var functions = entities.Functions.Written;

        if (
            functions.Members.Find(GoodbType.From(value.Type), value.Scalar, member) is { } computed
        )
        {
            return functions.Judged(computed).ResultType is { } type
                ? new ReceiverType.OfValue(type.Name)
                : null;
        }

        return
            MethodCatalog.PropertiesOf(value.Type).FirstOrDefault(x => x.Name == member)
                is { Result: { } result }
            ? new ReceiverType.OfValue(result)
            : null;
    }

    private ReceiverType? OfExpression(Expression expression) =>
        expression switch
        {
            NameExpression path => OfPath(path),
            ParameterExpression parameter => OfParameter(parameter.Name),
            GroupedExpression grouped => Of(grouped.Children.First()),
            SubqueryExpression subquery => RowsOf(subquery),
            PropertyExpression property => Of(property.Receiver) is ReceiverType.OfValue value
                ? PropertyOf(value, property.Name)
                : null,
            AggregateCallExpression call => OfAggregate(call),
            FunctionExpression { IsOfTheDatabase: true } call => OfFunction(call),
            FunctionExpression call => OfTheLanguage(call),
            ItemExpression item => OfItem(item),
            InZoneExpression => new ReceiverType.OfValue("LocalDateTime"),
            JsonValueExpression { Keys.Count: 0 } cast => cast.Target is { } target
                ? new ReceiverType.OfValue(target.Type.Name) { Scalar = target.Scalar }
                : null,
            JsonValueExpression json => JsonValueTypes.IsSupported(json.TypeName)
                ? new ReceiverType.OfValue(json.TypeName)
                : null,
            LiteralExpression { Kind: LiteralKind.Text } => new ReceiverType.OfValue("String"),
            LiteralExpression { Kind: LiteralKind.Boolean } => new ReceiverType.OfValue("Bool"),
            LiteralExpression { Kind: LiteralKind.Number } literal => new ReceiverType.OfValue(
                LiteralTypes.NaturalType(literal.Text).Name
            ),
            ComparisonExpression
            or LogicalExpression
            or NotExpression
            or NullTestExpression
            or MembershipExpression
            or LikeExpression => new ReceiverType.OfValue("Bool"),
            ArithmeticExpression arithmetic => OfArithmetic(arithmetic),
            CoalesceExpression coalesce => OfEither(coalesce.Left, coalesce.Right),
            ChoiceExpression choice => OfEither(choice.Then, choice.Otherwise),
            _ => null,
        };

    private static ReceiverType.OfValue? OfTheLanguage(FunctionExpression call) =>
        LanguageFunctions.Find(call.Name) is { Duration: null } function
            ? new ReceiverType.OfValue(function.Result.Name)
            : null;

    // The days between two dates are a number of them, and a text beside a date is one (117).
    private ReceiverType? OfArithmetic(ArithmeticExpression arithmetic)
    {
        var left = Of(arithmetic.Left);
        var right = Of(arithmetic.Right);

        var isDifference =
            arithmetic.Operator == ArithmeticOperator.Subtract
            && (IsDate(left) || IsDate(right))
            && (IsDate(left) || IsText(arithmetic.Left))
            && (IsDate(right) || IsText(arithmetic.Right));

        return isDifference
            ? new ReceiverType.OfValue(GoodbType.Int.Name)
            : WithScalar(left ?? right, scalar: null);
    }

    private static bool IsText(Expression written) =>
        written.Unwrapped is LiteralExpression { Kind: LiteralKind.Text };

    private static bool IsDate(ReceiverType? type) =>
        type is ReceiverType.OfValue value && value.Type == GoodbType.Date.Name;

    // What is one or the other of two values is of a scalar where both are, or where the other is written (092).
    private ReceiverType? OfEither(Expression first, Expression second)
    {
        var one = Of(first);
        var other = Of(second);

        var scalar =
            first.Unwrapped is LiteralExpression or NullExpression ? ScalarOf(other)
            : second.Unwrapped is LiteralExpression or NullExpression
            || ScalarOf(one) == ScalarOf(other)
                ? ScalarOf(one)
            : null;

        return WithScalar(one ?? other, scalar);
    }

    private static string? ScalarOf(ReceiverType? type) => (type as ReceiverType.OfValue)?.Scalar;

    private static ReceiverType? WithScalar(ReceiverType? type, string? scalar) =>
        type is ReceiverType.OfValue value ? value with { Scalar = scalar } : type;

    // 'map[key]' (047) is one of the rows of a map of entities. That of a map of values has no members to offer.
    private ReceiverType? OfItem(ItemExpression item) => ElementOf(Of(item.Receiver));

    private ReceiverType.OfRows RowsOf(SubqueryExpression subquery)
    {
        var (entity, sourceType) = SourceOf(subquery);

        if (!subquery.Query.HasSelect)
        {
            return new ReceiverType.OfRows(entity);
        }

        var select = subquery.Query.Select;

        if (select.Value is { } value)
        {
            var selected = SelectedValueType(subquery.Query, subquery.Query.SourceSegments, value);

            return new ReceiverType.OfRows(entity) { SelectedValue = selected };
        }

        if (
            select.Shape is null
            && select.Composition is null
            && select.Projection.Count == 0
            && ElementOf(sourceType) is ReceiverType.OfValue { Type: var inherited }
        )
        {
            return new ReceiverType.OfRows(entity) { SelectedValue = inherited };
        }

        return new ReceiverType.OfRows(entity);
    }

    private (CatalogEntity? Entity, ReceiverType? SourceType) SourceOf(SubqueryExpression subquery)
    {
        if (subquery.Query.ReadsQueries)
        {
            return (RowOf(subquery.Query.SourceQueries, subquery.Query.Alias), null);
        }

        var source = subquery.Query.SourceSegments;

        if (source.Count == 1 && !subquery.Query.IsLetSource && !subquery.Query.IsGroupSource)
        {
            return (entities.Find(source[0].Text, module), null);
        }

        var sourceType = OfPath(new NameExpression(source, subquery.Location));

        return ((sourceType as ReceiverType.OfRows)?.Entity, sourceType);
    }

    private string? SelectedValueType(
        QueryBlockModel query,
        EquatableArray<NameSegment> source,
        Expression value
    ) => Inside(query, source).Of(value) is ReceiverType.OfValue { Type: var type } ? type : null;

    /// <summary>The types of the names that the clauses and <c>select</c> of <paramref name="query"/> see.</summary>
    public ScopeTypes Inside(QueryBlockModel query) => Inside(query, query.SourceSegments);

    // The types of the names that the 'select' of a query sees.
    private ScopeTypes Inside(QueryBlockModel query, EquatableArray<NameSegment> source)
    {
        var isNamedSource = query.IsLetSource || query.IsGroupSource;
        var mark = scope.Names.Count;

        var innerNames = new List<ScopedName>(scope.Names);

        innerNames.AddRange(
            query.LetsBefore.Select(x => new ScopedName(x.Name, NameOrigin.Let) { Value = x.Value })
        );

        innerNames.Add(
            new(
                query.Alias,
                NameOrigin.Row,
                Entity: source.Count == 1 && !isNamedSource ? source[0].Text : null
            )
            {
                Over =
                    source.Count > 1 || isNamedSource
                        ? new NameExpression(source, query.Location)
                        : null,
                Queries = query.ReadsQueries ? query.SourceQueries : null,
            }
        );

        foreach (var clause in query.Clauses)
        {
            if (clause is LetClause let)
            {
                innerNames.Add(new(let.Name, NameOrigin.Let) { Value = let.Value });
            }
            else if (clause is JoinClause join)
            {
                innerNames.Add(
                    new(join.Alias, NameOrigin.Row, Entity: join.Entity?.Text)
                    {
                        Over = join.Path,
                        MayHaveNoRow = join.IsLeft,
                    }
                );
            }
            else if (clause is GroupClause group)
            {
                var preGroup = new List<ScopedName>(innerNames);
                innerNames.RemoveRange(mark, innerNames.Count - mark);

                innerNames.Add(
                    new(group.Alias, NameOrigin.Group, group.AliasLocation)
                    {
                        Group = group,
                        PreGroupNames = preGroup,
                    }
                );
            }
        }

        var innerScope = scope with { Names = innerNames };

        return new ScopeTypes(innerScope, entities, module, _activeLets, _depth);
    }

    private ReceiverType.OfValue? OfAggregate(AggregateCallExpression call)
    {
        if (AggregateFunctions.ShapeOf(call.Kind).Result is { } fixedResult)
        {
            return new ReceiverType.OfValue(fixedResult.Name);
        }

        var read = call.ReadBy(x => AggregatableValueOf(Of(x)) is not null);

        return
            AggregatableValueOf(Of(read.Argument)) is { } element
            && !string.IsNullOrWhiteSpace(element)
            && AggregateFunctions.ResultTypeOf(call.Kind, GoodbType.From(element)) is { } result
            ? new ReceiverType.OfValue(result.Name)
            : null;
    }

    private ReceiverType.OfValue? OfFunction(FunctionExpression call) =>
        entities.Functions.ResultTypeOf(call, module) is { } result
            ? new ReceiverType.OfValue(result.Name)
            : null;

    private ReceiverType? OfPath(NameExpression path)
    {
        var type = OfRoot(path.Segments[0].Text);

        foreach (var segment in path.Segments.Skip(1))
        {
            type = MemberOf(type, segment.Text);
        }

        return type;
    }

    private ReceiverType? OfRoot(string root) =>
        scope.Names.LastOrDefault(x => x.Text == root) is { Text: not null } name
            ? OfName(name)
            : OfParameter(root);

    /// <summary>
    /// What a path is where only the row itself is read, which holds of a reference the key that it refers by; null where
    /// the path leaves the row.
    /// </summary>
    public ReceiverType? HeldAt(NameExpression path) =>
        path
            .Segments.Skip(1)
            .Aggregate(
                OfRoot(path.Segments[0].Text),
                (held, x) => KeyTypeOf(MemberOf(held, x.Text), exposesKeyParts: true)
            );

    public ReceiverType? OfName(ScopedName name) =>
        name.Origin switch
        {
            NameOrigin.Row when name.Queries is { } queries => new ReceiverType.OfRow(
                RowOf(queries, name.Text)
            ),
            NameOrigin.Row when name.Text == WrittenFunction.This => RowExtended(name.Entity!),
            NameOrigin.Row when name.Over is null => RowNamed(name.Entity),
            NameOrigin.Let => OfLet(name),
            NameOrigin.Item => RecordNamed(name.Entity),
            NameOrigin.Group => OfGroup(name),
            _ => name.Over is { } over ? RowOfPath(Of(over)) : null,
        };

    private ReceiverType.OfGroup? OfGroup(ScopedName name)
    {
        if (name.Group is not { } clause)
        {
            return null;
        }

        var preScope = scope with { Names = name.PreGroupNames ?? [] };
        var preTypes = new ScopeTypes(preScope, entities, module, _activeLets, _depth);

        var keys = clause
            .Keys.Select(x => new ReceiverType.NamedMember(
                x.Name,
                KeyTypeOf(preTypes.Of(x.Value), exposesKeyParts: true),
                preTypes.IsNullable(x.Value)
            ))
            .ToList();

        var element = GroupElementOf(clause, preTypes);

        return new ReceiverType.OfGroup(keys, element);
    }

    private ReceiverType? OfLet(ScopedName name)
    {
        if (_lets.TryGetValue(name.Text, out var known))
        {
            return known;
        }

        if (!_activeLets.Add(name.Text))
        {
            return null;
        }

        try
        {
            var type = name.Value is { } value ? Of(value) : null;
            _lets[name.Text] = type;

            return type;
        }
        finally
        {
            _activeLets.Remove(name.Text);
        }
    }

    private ReceiverType.OfRecord? RecordNamed(string? name) =>
        name is not null && entities.Record(name, module) is { } found
            ? new ReceiverType.OfRecord(found.Model)
            : null;

    private ReceiverType.OfRow? RowNamed(string? entity) =>
        entity is not null && entities.Find(entity, module) is { } found
            ? new ReceiverType.OfRow(found)
            : null;

    // 'this' in an extension (106) is a row of an entity, or of whatever extends a trait.
    private ReceiverType.OfRow? RowExtended(string type) =>
        entities.Extended(type, module) is { } found ? new ReceiverType.OfRow(found) : null;

    private ReceiverType? OfParameter(string name)
    {
        if (scope.Parameters.FirstOrDefault(x => x.Name == name) is not { } parameter)
        {
            return null;
        }

        // No member of one that may be missing is read (ORM441).
        if (parameter is { HoldsOneRecord: true, MayBeMissing: false, Record: { } record })
        {
            return RecordNamed(record);
        }

        return parameter.EntityTypeLocation is not null
            ? RowNamed(parameter.DslType)
            : new ReceiverType.OfValue(parameter.DslType) { Scalar = parameter.Scalar };
    }

    private ReceiverType? KeyMemberOf(ReceiverType.OfKey key, string member)
    {
        var matched = key
            .Parts.Where(x => x.Path.Count > 0 && x.Path[0] == member)
            .Select(x => new ReceiverType.KeyPart([.. x.Path.Skip(1)], x.DslType))
            .ToList();

        if (matched.Count == 0)
        {
            return null;
        }

        if (matched.Count == 1 && matched[0].Path.Count == 0)
        {
            return new ReceiverType.OfValue(matched[0].DslType);
        }

        if (
            key.Entity.Model.References.FirstOrDefault(x =>
                x.Kind == ReferenceKind.Ref && x.Name == member
            )
                is { } reference
            && entities.Target(key.Entity, reference) is { } target
        )
        {
            return new ReceiverType.OfKey(target, matched);
        }

        return new ReceiverType.OfValue(matched[0].DslType);
    }

    private bool IsNullable(Expression expression)
    {
        if (_depth == MaxDepth)
        {
            return false;
        }

        _depth++;

        try
        {
            return expression switch
            {
                NullExpression => true,
                GroupedExpression grouped => IsNullable(grouped.Inner),
                JsonValueExpression { Keys.Count: 0 } cast => IsNullable(cast.Document)
                    || (
                        cast.Target is { } target
                        && ValueTypeOf(cast.Document) is { } held
                        && ValueCasts.MayGiveNull(GoodbType.From(held), target.Type)
                    ),
                JsonValueExpression => true,
                NameExpression path => IsNullablePath(path),
                ArithmeticExpression arithmetic => IsNullable(arithmetic.Left)
                    || IsNullable(arithmetic.Right),
                CoalesceExpression coalesce => IsNullable(coalesce.Right),
                ChoiceExpression choice => IsNullable(choice.Then) || IsNullable(choice.Otherwise),
                AggregateCallExpression call => call.Kind
                    is AggregateKind.Average
                        or AggregateKind.Min
                        or AggregateKind.Max,
                _ => false,
            };
        }
        finally
        {
            _depth--;
        }
    }

    private bool IsNullableLet(string name, Expression value)
    {
        if (!_activeLets.Add(name))
        {
            return false;
        }

        try
        {
            return IsNullable(value);
        }
        finally
        {
            _activeLets.Remove(name);
        }
    }

    private bool IsNullablePath(NameExpression path)
    {
        if (path.Segments.Any(x => x.IsConditional))
        {
            return true;
        }

        var root = path.Segments[0].Text;
        var scoped = scope.Names.LastOrDefault(x => x.Text == root);

        if (scoped is { MayHaveNoRow: true })
        {
            return true;
        }

        if (path.Segments.Count == 1)
        {
            if (scoped is { Origin: NameOrigin.Let, Value: { } letValue })
            {
                return IsNullableLet(scoped.Text, letValue);
            }

            return scope.Parameters.FirstOrDefault(x => x.Name == root)?.MayBeMissing == true;
        }

        var current = scoped is { Text: not null } ? OfName(scoped) : OfParameter(root);

        for (var i = 1; i < path.Segments.Count; i++)
        {
            var member = path.Segments[i].Text;

            if (current is ReceiverType.OfRow { Entity: var entity })
            {
                if (entity.Model.Properties.FirstOrDefault(x => x.Name == member) is { } prop)
                {
                    return prop.IsNullable;
                }

                if (ComputedOf(entity, member) is { ResultCanBeNull: true })
                {
                    return true;
                }

                if (
                    entity.Model.References.FirstOrDefault(x => x.Name == member) is { } reference
                    && !reference.IsRequired
                )
                {
                    return true;
                }
            }
            else if (
                current is ReceiverType.OfGroup group
                && group.Keys.FirstOrDefault(x => x.Name == member) is { IsNullable: true }
            )
            {
                return true;
            }
            else if (
                current is ReceiverType.OfGroupShape shape
                && shape.Fields.FirstOrDefault(x => x.Name == member) is { IsNullable: true }
            )
            {
                return true;
            }

            current = MemberOf(current, member);
        }

        return false;
    }

    // A to-one reference grouped as a key or kept in 'group { … }' holds its key value, not a navigable row (086, 087).
    private ReceiverType? KeyTypeOf(ReceiverType? type, bool exposesKeyParts)
    {
        if (
            type
            is not ReceiverType.OfRow { Entity: var target, Via: var reference, Owner: var owner }
        )
        {
            return type;
        }

        if (reference is not null && owner is not null)
        {
            var columns = entities.ColumnsOf(owner, reference, entities.Naming);

            if (entities.ReferenceKeyOf(owner, reference, entities.Naming) is { } resolved)
            {
                var byReferenced = columns
                    .GroupBy(x => x.Referenced, System.StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), System.StringComparer.Ordinal);

                var parts = resolved
                    .KeyType.Parts.Where(x => byReferenced.ContainsKey(x.Column))
                    .Select(x =>
                    {
                        var column = byReferenced[x.Column];

                        return new ReceiverType.KeyPart(column.Path, column.DslType);
                    })
                    .ToList();

                if (parts.Count > 0)
                {
                    return KeyShapeOf(target, parts, exposesKeyParts);
                }
            }

            if (columns.Count > 0)
            {
                return KeyShapeOf(
                    target,
                    [.. columns.Select(x => new ReceiverType.KeyPart(x.Path, x.DslType))],
                    exposesKeyParts
                );
            }
        }

        var keyColumns = entities.KeyOf(target, entities.Naming).Columns;

        return keyColumns.Count > 0
            ? KeyShapeOf(
                target,
                [.. keyColumns.Select(x => new ReceiverType.KeyPart(x.Path, x.DslType))],
                exposesKeyParts
            )
            : new ReceiverType.OfValue(target.Model.Name);
    }

    private static ReceiverType KeyShapeOf(
        CatalogEntity target,
        IReadOnlyList<ReceiverType.KeyPart> parts,
        bool exposesKeyParts
    ) =>
        exposesKeyParts
            ? new ReceiverType.OfKey(target, parts)
            : new ReceiverType.OfValue(target.Model.Name);

    private static ReceiverType? GroupElementOf(GroupClause clause, ScopeTypes preTypes) =>
        clause.Rows.IsShape
            ? new ReceiverType.OfGroupShape([
                .. clause.Rows.Members.Select(x => new ReceiverType.NamedMember(
                    x.Name,
                    preTypes.KeyTypeOf(preTypes.Of(x.Value), exposesKeyParts: false),
                    preTypes.IsNullable(x.Value)
                )),
            ])
        : preTypes.RowOf(clause.Rows.Alias!) is { } entity ? new ReceiverType.OfRow(entity)
        : null;

    private static string? TypeOfMember(CatalogEntity? entity, string? member) =>
        entity?.Model.Properties.FirstOrDefault(x => x.Name == member)?.DslType;

    /// <summary>
    /// The single value type that summary and <c>all</c> aggregates can read directly: a query's selected scalar value
    /// or an entity-backed value collection (047), excluding bare table collections (048).
    /// </summary>
    public static string? AggregatableValueOf(ReceiverType? over) =>
        over switch
        {
            ReceiverType.OfRows { SelectedValue: { } selected } => selected,
            ReceiverType.OfReadValues values => values.Element,
            _ => null,
        };

    // A 'join' follows a reference too (120), which leads to the row itself.
    private static ReceiverType? RowOfPath(ReceiverType? over) =>
        over is ReceiverType.OfRow row ? new ReceiverType.OfRow(row.Entity) : ElementOf(over);

    /// <summary>
    /// The element type of a collection of rows or values, as read by an item access or an aggregate query.
    /// </summary>
    public static ReceiverType? ElementOf(ReceiverType? over) =>
        over switch
        {
            ReceiverType.OfGroup { Element: { } element } => element,
            ReceiverType.OfRows { SelectedValue: { } selected } => new ReceiverType.OfValue(
                selected
            ),
            ReceiverType.OfRows { Element: { } element } => new ReceiverType.OfValue(element),
            ReceiverType.OfRows { Entity: { } entity } => new ReceiverType.OfRow(entity),
            ReceiverType.OfReadValues values => new ReceiverType.OfValue(values.Element),
            _ => null,
        };
}
