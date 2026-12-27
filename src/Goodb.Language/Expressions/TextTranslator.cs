using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>The methods, the property and the patterns of text (025 FR-009 to FR-012).</summary>
internal sealed class TextTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    public Operand? Property(PropertyExpression property)
    {
        var receiver = expressions.Translate(property.Receiver, expected: null);

        if (receiver is null)
        {
            return null;
        }

        if (property.Name != "Length")
        {
            scope.Invalid(
                property.Location,
                $"'{property.Name}' is not a property of a value; a String has 'Length'"
            );

            return null;
        }

        return Length(receiver, property.Location);
    }

    public Operand? Length(Operand receiver, LocationInfo location)
    {
        if (receiver.Type != GoodbType.String && !receiver.Type.IsBinary)
        {
            scope.Invalid(
                location,
                $"'Length' is a property of a String or a Bytes, not of a {receiver.TypeName}"
            );

            return null;
        }

        var function = receiver.Type.IsBinary ? TextFunction.ByteLength : TextFunction.Length;

        return new Operand(new TextFunctionExpr(function, receiver.Sql), GoodbType.Int)
        {
            CanBeNull = receiver.CanBeNull,
        };
    }

    public Operand? Call(CallExpression call)
    {
        if (call.Method == "Length")
        {
            return LengthCall(call);
        }

        var function = call.Method switch
        {
            "Contains" => TextFunction.Contains,
            "StartsWith" => TextFunction.StartsWith,
            "EndsWith" => TextFunction.EndsWith,
            "ToLower" => TextFunction.ToLower,
            "ToUpper" => TextFunction.ToUpper,
            "Trim" => TextFunction.Trim,
            _ => (TextFunction?)null,
        };

        if (function is not { } known)
        {
            scope.Invalid(
                call.Location,
                $"'{call.Method}' is not a method; a String has 'Contains', 'StartsWith', 'EndsWith', 'ToLower', 'ToUpper' and 'Trim'"
            );

            return null;
        }

        var looks =
            known is TextFunction.Contains or TextFunction.StartsWith or TextFunction.EndsWith;

        var arguments = looks ? 1 : 0;

        if (call.Arguments.Count != arguments)
        {
            scope.Invalid(
                call.Location,
                $"'{call.Method}' takes {(looks ? "one argument" : "no argument")}"
            );

            return null;
        }

        if (
            looks
            && scope.ReportsSelfComparison(
                call.Receiver,
                call.Arguments[0],
                "." + call.Method,
                call.Location
            )
        )
        {
            return null;
        }

        var receiver = expressions.Translate(call.Receiver, expected: null);

        if (receiver is null || looks && scope.RefusesMissing(receiver, call.Location))
        {
            return null;
        }

        if (receiver.Type != GoodbType.String)
        {
            scope.Invalid(
                call.Location,
                $"'{call.Method}' is a method of a String, not of a {receiver.TypeName}"
            );

            return null;
        }

        return looks ? Search(call, known, receiver) : Transformed(call, known, receiver);
    }

    // Written as a call only for a Bytes (054): a String has 'Length' as a property, as in C#.
    private Operand? LengthCall(CallExpression call)
    {
        if (call.Arguments.Count > 0)
        {
            scope.Invalid(call.Location, "'Length' takes no argument");

            return null;
        }

        var receiver = expressions.Translate(call.Receiver, expected: null);

        if (receiver is null)
        {
            return null;
        }

        if (!receiver.Type.IsBinary)
        {
            scope.Invalid(
                call.Location,
                $"'Length()' is of a Bytes, not of a {receiver.TypeName}; a String has 'Length'"
            );

            return null;
        }

        return Length(receiver, call.Location);
    }

    private Operand? Search(CallExpression call, TextFunction function, Operand receiver)
    {
        var written = call.Arguments[0];
        var argument = expressions.Translate(written, GoodbType.String);

        if (argument is null || scope.RefusesMissing(argument, written.Location))
        {
            return null;
        }

        if (!argument.Type.IsText)
        {
            scope.Invalid(
                written.Location,
                $"'{call.Method}' looks for a text, not for a {argument.TypeName}"
            );

            return null;
        }

        return new Operand(
            new TextFunctionExpr(function, receiver.Sql, argument.Sql),
            GoodbType.Bool
        )
        {
            CanBeNull = receiver.CanBeNull || argument.CanBeNull,
        };
    }

    private Operand Transformed(CallExpression call, TextFunction function, Operand receiver)
    {
        if (function is TextFunction.ToLower or TextFunction.ToUpper)
        {
            scope.Report(DiagnosticDescriptors.AsciiOnlyCase, call.Location, call.Method);
        }

        return new Operand(new TextFunctionExpr(function, receiver.Sql), GoodbType.String)
        {
            CanBeNull = receiver.CanBeNull,
        };
    }

    public Operand? Like(LikeExpression like)
    {
        var operand = expressions.Translate(like.Operand, expected: null);

        if (operand is null || scope.RefusesMissing(operand, like.Location))
        {
            return null;
        }

        if (operand.Type != GoodbType.String)
        {
            scope.Invalid(like.Location, $"'like' matches a String, not a {operand.TypeName}");
            return null;
        }

        if (like.Pattern.Unwrapped is not LiteralExpression { Kind: LiteralKind.Text } literal)
        {
            scope.Invalid(
                like.Pattern.Location,
                "'like' takes a literal pattern; for a value use 'Contains' or 'StartsWith'"
            );

            return null;
        }

        if (!LikePattern.TryParse(literal.Text, out var pattern, out var problem))
        {
            scope.Invalid(literal.Location, problem);
            return null;
        }

        return new Operand(new LikeExpr(operand.Sql, pattern), GoodbType.Bool)
        {
            CanBeNull = operand.CanBeNull,
        };
    }
}
