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

        var value = expressions.Translate(cast.Document, expected: null);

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
            return new Operand(ArithmeticTranslator.Widened(value, type), type)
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
