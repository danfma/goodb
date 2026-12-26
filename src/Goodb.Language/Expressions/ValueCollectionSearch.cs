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
            "Contains" when !collection.IsMap => Contains(call, receiver, collection),
            "ContainsKey" when collection.IsMap => ContainsKey(call, receiver, collection),
            "Count" => Count(call, receiver),
            "Contains" => Refuse(
                call.Location,
                "a Map is searched by its keys, with 'ContainsKey'"
            ),
            "ContainsKey" => Refuse(
                call.Location,
                $"'ContainsKey' is a method of a Map, not of a {collection.Kind}"
            ),
            _ => Unsupported(
                call.Location,
                $"'{call.Method}' of a collection of values does not exist yet; it has 'Contains', 'ContainsKey' and 'Count'"
            ),
        };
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

    // The one argument, as a value of the type that the collection holds.
    private Operand? Sought(CallExpression call, GoodbType type)
    {
        if (call.Arguments.Count != 1)
        {
            Refuse(call.Location, $"'{call.Method}' takes one argument");

            return null;
        }

        var written = call.Arguments[0];
        var sought = expressions.Translate(written, type);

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
            CanBeNull = receiver.CanBeNull,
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
