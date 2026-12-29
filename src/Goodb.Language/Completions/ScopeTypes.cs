using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// What the names in scope are, and what is reached from them: enough of the types of expressions to say what may follow
/// <c>value.</c> in a text that does not parse, where no unit has a plan.
/// </summary>
internal sealed class ScopeTypes(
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

    /// <summary>What a member of a row is, or of the one that each of the rows before it reaches.</summary>
    public ReceiverType? MemberOf(ReceiverType? receiver, string member)
    {
        if (receiver is not ReceiverType.OfRow { Entity: var entity })
        {
            return null;
        }

        if (entity.Model.Properties.FirstOrDefault(x => x.Name == member) is { } property)
        {
            return new ReceiverType.OfValue(property.DslType);
        }

        if (entity.Model.References.FirstOrDefault(x => x.Name == member) is not { } reference)
        {
            return null;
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
                    Methods = MethodCatalog.OfTable(reference.Kind),
                    Key = reference.KeyType,
                    Element = reference.CollectionTable.Record is null
                        ? TypeOfMember(target, CollectionTables.Value)
                        : null,
                }
            : reference.Kind != ReferenceKind.Ref
                ? new ReceiverType.OfRows(target) { Key = reference.KeyType }
            : target is null ? null
            : new ReceiverType.OfRow(target);
    }

    private ReceiverType? OfExpression(Expression expression) =>
        expression switch
        {
            NameExpression path => OfPath(path),
            ParameterExpression parameter => OfParameter(parameter.Name),
            GroupedExpression grouped => Of(grouped.Children.First()),
            SubqueryExpression subquery => RowsOf(subquery),
            PropertyExpression { Name: MethodCatalog.Length } => new ReceiverType.OfValue("Int"),
            CallExpression call => OfCall(call),
            AggregateCallExpression call => OfAggregate(call),
            FunctionExpression { IsOfTheDatabase: true } call => OfFunction(call),
            ItemExpression item => OfItem(item),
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
            ArithmeticExpression arithmetic => Of(arithmetic.Left) ?? Of(arithmetic.Right),
            CoalesceExpression coalesce => Of(coalesce.Left) ?? Of(coalesce.Right),
            ChoiceExpression choice => Of(choice.Then) ?? Of(choice.Otherwise),
            _ => null,
        };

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
        var source = subquery.Query.SourceSegments;

        if (source.Count == 1 && !subquery.Query.IsLetSource)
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
    )
    {
        var innerNames = new List<ScopedName>(scope.Names)
        {
            new(
                query.Alias,
                NameOrigin.Row,
                Entity: source.Count == 1 && !query.IsLetSource ? source[0].Text : null
            )
            {
                Over =
                    source.Count > 1 || query.IsLetSource
                        ? new NameExpression(source, query.Location)
                        : null,
            },
        };

        foreach (var clause in query.Clauses)
        {
            if (clause is LetClause let)
            {
                innerNames.Add(new(let.Name, NameOrigin.Let) { Value = let.Value });
            }
            else if (clause is JoinClause join)
            {
                innerNames.Add(
                    new(join.Alias, NameOrigin.Row, Entity: join.Entity.Text)
                    {
                        MayHaveNoRow = join.IsLeft,
                    }
                );
            }
        }

        var innerScope = scope with { Names = innerNames };
        var innerTypes = new ScopeTypes(innerScope, entities, module, _activeLets, _depth);

        return innerTypes.Of(value) is ReceiverType.OfValue { Type: var type } ? type : null;
    }

    private ReceiverType.OfValue? OfAggregate(AggregateCallExpression call)
    {
        if (AggregateFunctions.ShapeOf(call.Kind).Result is { } fixedResult)
        {
            return new ReceiverType.OfValue(fixedResult.Name);
        }

        return
            AggregatableValueOf(Of(call.Argument)) is { } element
            && !string.IsNullOrWhiteSpace(element)
            && AggregateFunctions.ResultTypeOf(call.Kind, GoodbType.From(element)) is { } result
            ? new ReceiverType.OfValue(result.Name)
            : null;
    }

    private ReceiverType.OfValue? OfCall(CallExpression call) =>
        MethodCatalog.OfText.FirstOrDefault(x => x.Name == call.Method) is { } text
        && Of(call.Receiver) is ReceiverType.OfValue { Type: "String" }
        && text.Result == "String"
            ? new ReceiverType.OfValue("String")
            : null;

    private ReceiverType.OfValue? OfFunction(FunctionExpression call) =>
        entities.Functions.Find(call.Library ?? module, call.Name) is { } function
            ? new ReceiverType.OfValue(function.ResultType)
            : null;

    private ReceiverType? OfPath(NameExpression path)
    {
        var root = path.Segments[0].Text;

        var type = scope.Names.LastOrDefault(x => x.Text == root) is { Text: not null } name
            ? OfName(name)
            : OfParameter(root);

        foreach (var segment in path.Segments.Skip(1))
        {
            type = MemberOf(type, segment.Text);
        }

        return type;
    }

    private ReceiverType? OfName(ScopedName name) =>
        name.Origin switch
        {
            NameOrigin.Row when name.Over is null => RowNamed(name.Entity),
            NameOrigin.Let => OfLet(name),
            NameOrigin.Item => RecordNamed(name.Entity),
            _ => name.Over is { } over ? ElementOf(Of(over)) : null,
        };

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
            : new ReceiverType.OfValue(parameter.DslType);
    }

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

    // The element type of a collection of rows or values, as read by an item access or an aggregate query.
    private static ReceiverType? ElementOf(ReceiverType? over) =>
        over switch
        {
            ReceiverType.OfRows { SelectedValue: { } selected } => new ReceiverType.OfValue(
                selected
            ),
            ReceiverType.OfRows { Element: { } element } => new ReceiverType.OfValue(element),
            ReceiverType.OfRows { Entity: { } entity } => new ReceiverType.OfRow(entity),
            ReceiverType.OfReadValues values => new ReceiverType.OfValue(values.Element),
            _ => null,
        };
}
