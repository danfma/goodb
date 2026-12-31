using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Types <c>value as Type</c> and turns it into SQL that never fails (092).</summary>
internal sealed class ValueCastTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    public Operand? Cast(JsonValueExpression cast)
    {
        if (scope.JsonReadRefusal is { } refusal)
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueNotAllowedHere,
                cast.Location,
                $"'as {cast.TypeName}'",
                refusal
            );

            return null;
        }

        if (scope.IsCollection(cast.Document) || scope.IsValueCollection(cast.Document))
        {
            return Misplaced(cast, "'as' takes one value, not a collection");
        }

        // Where the aggregate becomes a column of the block that groups, nothing around it says its type any more.
        var document =
            cast.Document.Unwrapped is AggregateCallExpression call
            && cast.Target is { Scalar: null } asked
                ? call with
                {
                    AskedType = asked.Type,
                }
                : cast.Document;

        var value = expressions.Translate(document, expected: null);

        if (value is null)
        {
            return null;
        }

        if (value.Type.IsJson)
        {
            return Misplaced(
                cast,
                value.Type == GoodbType.Json
                    ? $"write at least one key in brackets before 'as {cast.TypeName}', such as 'doc[\"key\"] as {cast.TypeName}'"
                    : $"a '{value.Type}' is not read by 'as'; use 'Json', and name a key of it"
            );
        }

        if (cast.Target is not { } target)
        {
            return Refused(cast, value, $"'{cast.TypeName}' is no value type and no scalar");
        }

        if (value.HasAskedType)
        {
            return value with { HasAskedType = false };
        }

        var own = value.ScalarName;

        if (value.Type == target.Type && own == target.Scalar)
        {
            scope.Report(
                DiagnosticDescriptors.CastToOwnType,
                cast.Location,
                own ?? value.Type.Name,
                cast.TypeName
            );

            return null;
        }

        return own is not null || target.Scalar is not null
            ? OfScalar(cast, value, target)
            : Converted(cast, value, target.Type);
    }

    // A scalar is a value of its base with a name, and with '@csharp' another type in C# alone: the value stays as it is.
    private Operand? OfScalar(JsonValueExpression cast, Operand value, CastTarget target)
    {
        if (value.ScalarName is { } own && (target.Scalar is not null || value.Type != target.Type))
        {
            return Refused(
                cast,
                value,
                $"a scalar is cast to its base alone; write '(… as {value.Type}) as {cast.TypeName}'"
            );
        }

        if (value.Type != target.Type)
        {
            return Refused(
                cast,
                value,
                $"only a value of its base is cast to a scalar; write '(… as {target.Type}) as {cast.TypeName}'"
            );
        }

        return new Operand(value.Sql, value.Type)
        {
            Scalar = target.Scalar,
            Converted = target.CSharp,
            Absence = value.Absence,
            Constant = value.Constant,
        };
    }

    private Operand? Converted(JsonValueExpression cast, Operand value, GoodbType type)
    {
        if (ValueCasts.Refusal(value.Type, type) is { } reason)
        {
            return Refused(cast, value, reason);
        }

        if (type.IsNumeric && value.Type.IsNumeric)
        {
            return new Operand(
                ComputedAs(value.Sql, type) ?? ArithmeticTranslator.Widened(value, type),
                type
            )
            {
                Absence = value.Absence,
                Constant = type.IsInteger ? value.Constant : null,
            };
        }

        var sql = new TextCastExpr(value.Sql, value.Type, type);

        return new Operand(sql, type)
        {
            Absence = sql.ReadsText ? value.Absence | Absence.Possible : value.Absence,
        };
    }

    // An aggregate that a database computes in the type that is asked for, which it is not narrowed before.
    private static SqlExpr? ComputedAs(SqlExpr sql, GoodbType type) =>
        sql switch
        {
            GroupExpr group => ComputedAs(group.Inner, type),
            AggregateExpr aggregate => aggregate.ComputedAs(type),
            ScalarExpr { Block: { Items: [ExpressionItem { Expr: AggregateExpr own } item] } block }
                when own.ComputedAs(type) is { } computed => new ScalarExpr(
                block with
                {
                    Items = [item with { Expr = computed, ValueType = type }],
                }
            ),
            _ => null,
        };

    private Operand? Misplaced(JsonValueExpression cast, string message)
    {
        scope.Report(DiagnosticDescriptors.JsonValueSourceNotJson, cast.Location, message);

        return null;
    }

    private Operand? Refused(JsonValueExpression cast, Operand value, string reason)
    {
        scope.Report(
            DiagnosticDescriptors.CastNotAllowed,
            cast.Location,
            cast.TypeName,
            value.ScalarName ?? value.Type.Name,
            reason
        );

        return null;
    }
}
