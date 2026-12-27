using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// The methods of a collection of values (037): <c>Contains</c> and <c>in</c>, <c>ContainsKey</c> of a <c>Map</c>, and
/// <c>Count</c>.
/// </summary>
internal sealed class ValueCollectionSearch(PredicateScope scope, PredicateTranslator expressions)
{
    public Operand? Call(CallExpression call)
    {
        var receiver = expressions.Translate(call.Receiver, expected: null);

        if (receiver is null || ValueCollectionType.Of(receiver.Type.Name) is not { } collection)
        {
            return null;
        }

        return call.Method switch
        {
            MethodCatalog.Contains when collection.IsMap => Refuse(
                call.Location,
                "a Map is searched by its keys, with 'ContainsKey'"
            ),
            MethodCatalog.ContainsKey when !collection.IsMap => Refuse(
                call.Location,
                $"'ContainsKey' is a method of a Map, not of a {collection.Kind}"
            ),
            MethodCatalog.Contains
            or MethodCatalog.ContainsKey when call.Arguments is [LambdaExpression lambda] => Refuse(
                lambda.Location,
                $"'{call.Method}' of a collection of values takes the value that is sought, and no lambda"
            ),
            MethodCatalog.Contains => Contains(call, receiver, collection),
            MethodCatalog.ContainsKey => ContainsKey(call, receiver, collection),
            MethodCatalog.Count => Count(call, receiver),
            _ => Unsupported(
                call.Location,
                $"'{call.Method}' of a collection of values does not exist yet; it has 'Contains', 'ContainsKey' and 'Count'"
            ),
        };
    }

    /// <summary>
    /// <c>map[key]</c>, the value of a key of a <c>Map</c> (047), which is no value where the map has no such key.
    /// </summary>
    public Operand? Item(ItemExpression item)
    {
        var receiver = expressions.Translate(item.Receiver, expected: null);

        if (receiver is null || ValueCollectionType.Of(receiver.Type.Name) is not { } collection)
        {
            return null;
        }

        if (!collection.IsMap)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidItemRead,
                item.Location,
                ItemRefusals.NotOfAMap(collection.Kind)
            );

            return null;
        }

        return ItemKey(item.Key, GoodbType.From(collection.Key!)) is { } key
            ? new Operand(
                new MapItemExpr(receiver.Sql, key, receiver.Type),
                GoodbType.From(collection.Element)
            )
            {
                Absence = Absence.Possible,
            }
            : null;
    }

    // The key as the text that names it in the stored map.
    private SqlExpr? ItemKey(Expression written, GoodbType type)
    {
        var isText = type.IsText || type.IsInteger;

        // A constant or a parameter of a key that is not its own text is bound as that text.
        if (!isText && written is LiteralExpression or ParameterExpression)
        {
            if (written is LiteralExpression literal && !WrittenKey.IsOf(literal, type))
            {
                scope.Refused(literal, type, member: null);

                return null;
            }

            return scope.MapKey(written, type);
        }

        if (expressions.Sought(written, type) is not { } key)
        {
            return null;
        }

        if (key.Type.MixesInstantWith(type) || key.Type != type && !key.Type.ConvertsTo(type))
        {
            scope.Incomparable(
                new Operand(key.Sql, type),
                key,
                written.Location,
                $"a value of type {type.Name} cannot be compared with a value of type {key.TypeName}"
            );

            return null;
        }

        return isText ? new KeyTextExpr(key.Sql, key.Type) : new KeyTextExpr(key.Sql, type);
    }

    private Operand? Contains(CallExpression call, Operand receiver, ValueCollectionType collection)
    {
        var element = GoodbType.From(collection.Element);

        return Sought(call, element) is { } sought
            ? Search(CollectionQuestion.Contains, receiver, sought.Sql, GoodbType.Bool)
            : null;
    }

    private Operand? ContainsKey(
        CallExpression call,
        Operand receiver,
        ValueCollectionType collection
    )
    {
        var type = GoodbType.From(collection.Key!);

        // The key of these types is the text that the value is in SQL, so any expression of the type can be one.
        var isText = type.IsText || type.IsInteger;

        if (!isText && call.Arguments.Count == 1)
        {
            return scope.MapKey(call.Arguments[0], type) is { } key
                ? Search(CollectionQuestion.ContainsKey, receiver, key, GoodbType.Bool)
                : null;
        }

        return Sought(call, type) is { } sought
            ? Search(CollectionQuestion.ContainsKey, receiver, sought.Sql, GoodbType.Bool)
            : null;
    }

    private Operand? Count(CallExpression call, Operand receiver) =>
        call.Arguments.Count == 0
            ? Search(CollectionQuestion.Count, receiver, sought: null, GoodbType.Int)
            : Unsupported(
                call.Location,
                "'Count' of a collection of values takes no condition yet"
            );

    /// <summary>The one argument, as a value of the type that the collection holds.</summary>
    public Operand? Sought(CallExpression call, GoodbType type)
    {
        if (call.Arguments.Count != 1)
        {
            Refuse(call.Location, $"'{call.Method}' takes one argument");

            return null;
        }

        var written = call.Arguments[0];
        var sought = expressions.Sought(written, type);

        if (sought is null)
        {
            return null;
        }

        if (sought.Type.MixesInstantWith(type))
        {
            Refuse(written.Location, $"a {type.Name} is sought, and this is a {sought.TypeName}");

            return null;
        }

        if (sought.Type != type && !sought.Type.ConvertsTo(type))
        {
            Refuse(
                written.Location,
                $"'{call.Written}' looks for a {type.Name}, not for a {sought.TypeName}"
            );

            return null;
        }

        // The databases disagree about whether a collection holds NULL.
        if (sought.CanBeNull)
        {
            Refuse(
                written.Location,
                $"'{call.Written}' looks for a value, and this one can be null"
            );

            return null;
        }

        return sought;
    }

    private static Operand Search(
        CollectionQuestion question,
        Operand receiver,
        SqlExpr? sought,
        GoodbType result
    ) =>
        new(new CollectionQuestionExpr(question, receiver.Sql, sought, receiver.Type), result)
        {
            Absence = receiver.Absence,
        };

    private Operand? Refuse(LocationInfo location, string message)
    {
        scope.Invalid(location, message);

        return null;
    }

    private Operand? Unsupported(LocationInfo location, string message)
    {
        scope.Report(DiagnosticDescriptors.UnsupportedForm, location, message);

        return null;
    }
}
