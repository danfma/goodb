using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Turns an assignment to a collection of values (037) into the column it writes: the whole collection from a parameter,
/// or one expression over the stored one for <c>+=</c>, <c>-=</c> and <c>[key] =</c>.
/// </summary>
internal sealed class CollectionAssignmentTranslator(
    UnitScope scope,
    string alias,
    Assignment assignment,
    string column,
    ValueCollectionType collection
)
{
    private GoodbType Type => GoodbType.From(collection.Name);

    /// <summary>The assignment, or null after reporting why there is none.</summary>
    public SqlAssignment? Translate()
    {
        if (assignment.Key is { } key)
        {
            return Put(key);
        }

        return assignment.Operator == AssignmentOperator.Replace ? Replaced() : Changed();
    }

    private SqlAssignment? Replaced()
    {
        var value = assignment.Value;

        if (value.Kind == CommandValueKind.Parameter && Declared(value.Text) is { } parameter)
        {
            return IsOfThisCollection(parameter)
                ? Bound(scope.Unit.InputOfParameter(parameter.Name, readsValue: false))
                : Mismatched(parameter);
        }

        return Refuse(
            value.Location,
            $"'{assignment.Column}' takes a parameter of type '{collection.Name}'; change its items with '+=' and '-='"
        );
    }

    private SqlAssignment? Put(CommandValue key)
    {
        if (!collection.IsMap)
        {
            return Refuse(
                key.Location,
                $"'{assignment.Column}' is a {collection.Name}; only a Map is written by key"
            );
        }

        if (assignment.HasChainedKeys)
        {
            return Refuse(
                key.Location,
                $"'{assignment.Column}' takes one key; chained keys are not supported on a Map"
            );
        }

        if (assignment.IsCoalescing)
        {
            return Refuse(
                assignment.Location,
                "an item of a Map is set with '=', and takes no '??='"
            );
        }

        if (assignment.Operator != AssignmentOperator.Replace)
        {
            return Refuse(assignment.Location, "an item of a Map is set with '='");
        }

        if (!ReadsTheRow())
        {
            return null;
        }

        var keyType = GoodbType.From(collection.Key!);
        var valueType = GoodbType.From(collection.Element);
        var boundKey = Single(key, collection.Key!);
        var boundValue = Single(assignment.Value, collection.Element);

        if (boundKey is null || boundValue is null)
        {
            return null;
        }

        return Change(
            CollectionOperation.Put,
            Text(new MapKeyInput(boundKey, keyType)),
            Text(new MapValueInput(boundValue, valueType))
        );
    }

    private SqlAssignment? Changed()
    {
        if (!ReadsTheRow())
        {
            return null;
        }

        var isAddition = assignment.Operator == AssignmentOperator.Add;

        if (collection.IsMap)
        {
            return isAddition
                ? Refuse(
                    assignment.Location,
                    $"'{assignment.Column}' is a Map; set an item with '{alias}.{assignment.Column}[key] = value'"
                )
                : Removed();
        }

        var operand = Operand();

        if (operand is null)
        {
            return null;
        }

        var operation =
            !isAddition ? CollectionOperation.Except
            : collection.IsSet ? CollectionOperation.Union
            : CollectionOperation.Concat;

        return Change(operation, operand, value: null);
    }

    private SqlAssignment? Removed() =>
        Single(assignment.Value, collection.Key!) is { } key
            ? Change(
                CollectionOperation.RemoveKey,
                Text(new MapKeyInput(key, GoodbType.From(collection.Key!))),
                value: null
            )
            : null;

    // What '+=' and '-=' take: a parameter of the collection's own kind, or one value, bound as a collection of one.
    private ParamExpr? Operand()
    {
        var value = assignment.Value;

        if (
            value.Kind == CommandValueKind.Parameter
            && Declared(value.Text) is { } parameter
            && (parameter.IsList || ValueCollectionType.Of(parameter.DslType) is not null)
        )
        {
            if (!IsOfThisCollection(parameter))
            {
                Mismatched(parameter);

                return null;
            }

            return Parameter(scope.Unit.InputOfParameter(parameter.Name, readsValue: false), Type);
        }

        if (Single(value, collection.Element) is not { } single)
        {
            return null;
        }

        var ofOne = GoodbType.From($"List<{collection.Element}>");

        return Parameter(new ElementInput(single), ofOne);
    }

    // One value of the type, or null after reporting why it is none.
    public SqlInput? Single(CommandValue value, string expected)
    {
        var type = GoodbType.From(expected);

        switch (value.Kind)
        {
            case CommandValueKind.Parameter when Declared(value.Text) is { } parameter:
                return OfParameter(parameter, expected, value.Location);

            case CommandValueKind.Parameter:
                scope.ReportUnknown(value.Text, value.Location);

                return null;

            case CommandValueKind.StringLiteral
            or CommandValueKind.NumberLiteral:
                return OfLiteral(
                    value.Text,
                    isQuoted: value.Kind == CommandValueKind.StringLiteral,
                    type,
                    value.Location
                );

            case CommandValueKind.Computed
                when value.Tree?.Unwrapped is LiteralExpression { Kind: LiteralKind.Boolean } flag
                    && type == GoodbType.Bool:
                return ConstantInput.Written(flag.Text, type);

            case CommandValueKind.WithRef
                when scope.Unit.Bindings.TryGetValue(value.Text, out var binding)
                    && binding is { IsNullable: false }
                    && ValueFit.Holds(expected, binding.Type.Name):
                return scope.Unit.InputOfBinding(value.Text);

            default:
                Refuse(
                    value.Location,
                    $"an item of '{assignment.Column}' is a {expected}: a parameter, a literal or a 'with' binding of that type"
                );

                return null;
        }
    }

    private ParameterInput? OfParameter(
        QueryParameter parameter,
        string expected,
        LocationInfo location
    )
    {
        if (
            !parameter.IsList
            && !parameter.IsOptional
            && !parameter.MayBeMissing
            && ValueFit.Holds(expected, parameter.DslType)
        )
        {
            return scope.Unit.InputOfParameter(parameter.Name, readsValue: false);
        }

        Mismatched(parameter, expected, location);

        return null;
    }

    private ConstantInput? OfLiteral(
        string text,
        bool isQuoted,
        GoodbType type,
        LocationInfo location
    )
    {
        if (LiteralTypes.CanBeAssigned(text, isQuoted, type))
        {
            return ConstantInput.Assigned(text, type);
        }

        Refuse(location, $"'{text}' is not a {type.Name}");

        return null;
    }

    public QueryParameter? Declared(string name) =>
        scope.Unit.Parameters.FirstOrDefault(x => x.Name == name);

    // Collections do not convert into each other: the parameter is of the member's own kind and element.
    public bool IsOfThisCollection(QueryParameter parameter) =>
        TypeOf(parameter) == collection.Name && !parameter.IsOptional;

    private static string TypeOf(QueryParameter parameter) =>
        parameter.IsList ? $"List<{parameter.DslType}>" : parameter.DslType;

    public SqlAssignment? Mismatched(
        QueryParameter parameter,
        string? expected = null,
        LocationInfo? location = null
    )
    {
        scope.Report(
            DiagnosticDescriptors.ParameterOfAnotherType,
            location ?? assignment.Value.Location,
            scope.Unit.Name,
            parameter.TypeAsWritten,
            parameter.Name,
            assignment.Column,
            expected ?? collection.Name
        );

        return null;
    }

    private bool ReadsTheRow()
    {
        if (scope.ReadsRow)
        {
            return true;
        }

        Refuse(
            assignment.Location,
            "an insert has no row to read, so it takes the whole collection, with '='"
        );

        return false;
    }

    private ParamExpr Parameter(SqlInput input, GoodbType type) =>
        new ParamExpr(scope.Add(input, type), type);

    private ParamExpr Text(SqlInput input) => Parameter(input, GoodbType.String);

    private SqlAssignment Bound(SqlInput input) =>
        new(column, new ParamValue(scope.Add(input, Type), Type));

    private SqlAssignment Change(CollectionOperation operation, SqlExpr operand, SqlExpr? value)
    {
        var member = new NameExpression(
            new EquatableArray<NameSegment>([
                new NameSegment(alias, assignment.Location),
                new NameSegment(assignment.Column, assignment.Location),
            ]),
            assignment.Location
        );

        var stored = new PredicateTranslator(scope).Value(member, Type)!.Sql;

        return new SqlAssignment(
            column,
            new ComputedValue(new CollectionChangeExpr(operation, stored, operand, value, Type))
        );
    }

    private SqlAssignment? Refuse(LocationInfo location, string message)
    {
        scope.Invalid(location, message);

        return null;
    }
}
