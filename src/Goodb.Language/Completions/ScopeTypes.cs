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
internal sealed class ScopeTypes(CursorScope scope, EntityCatalog entities, string module)
{
    // Each name may be made of the names before it, and no text is followed further than an expression may be high.
    private const int MaxDepth = ExpressionParser.MaxHeight;

    // A 'let' is used as often as it is written, and each use would follow every name that it is made of again.
    private readonly Dictionary<string, ReceiverType?> _lets = new(System.StringComparer.Ordinal);

    private int _depth;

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

    private static string? TypeOfMember(CatalogEntity? entity, string? member) =>
        entity?.Model.Properties.FirstOrDefault(x => x.Name == member)?.DslType;

    private ReceiverType? OfExpression(Expression expression) =>
        expression switch
        {
            NameExpression path => OfPath(path),
            ParameterExpression parameter => OfParameter(parameter.Name),
            GroupedExpression grouped => Of(grouped.Children.First()),
            SubqueryExpression subquery => RowsOf(subquery),
            PropertyExpression { Name: MethodCatalog.Length } => new ReceiverType.OfValue("Int"),
            CallExpression call => OfCall(call),
            FunctionExpression { IsOfTheDatabase: true } call => OfFunction(call),
            ItemExpression item => OfItem(item),
            LiteralExpression { Kind: LiteralKind.Text } => new ReceiverType.OfValue("String"),
            ArithmeticExpression arithmetic => Of(arithmetic.Left) ?? Of(arithmetic.Right),
            CoalesceExpression coalesce => Of(coalesce.Left) ?? Of(coalesce.Right),
            ChoiceExpression choice => Of(choice.Then) ?? Of(choice.Otherwise),
            _ => null,
        };

    // 'map[key]' (047) is one of the rows of a map of entities. That of a map of values has no members to offer.
    private ReceiverType? OfItem(ItemExpression item) => ElementOf(Of(item.Receiver));

    private ReceiverType.OfRows RowsOf(SubqueryExpression subquery)
    {
        var source = subquery.Query.SourceSegments;

        if (source.Count == 1)
        {
            return new ReceiverType.OfRows(entities.Find(source[0].Text, module));
        }

        var path = OfPath(new NameExpression(source, subquery.Location));

        return new ReceiverType.OfRows((path as ReceiverType.OfRows)?.Entity);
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

        // Known as nothing while it is followed, for one that is made of itself.
        _lets[name.Text] = null;

        var type = name.Value is { } value ? Of(value) : null;
        _lets[name.Text] = type;

        return type;
    }

    // What a lambda takes, of the rows or the values that its method is called on.
    private static ReceiverType? ElementOf(ReceiverType? over) =>
        over switch
        {
            ReceiverType.OfRows { Entity: { } entity } => new ReceiverType.OfRow(entity),
            ReceiverType.OfReadValues values => new ReceiverType.OfValue(values.Element),
            _ => null,
        };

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
}
