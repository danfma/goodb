using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>The methods, the property and the patterns of text (025 FR-009 to FR-012).</summary>
internal sealed class TextTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    public Operand? Property(Operand receiver, string name, LocationInfo location, OldForm? oldForm)
    {
        if (name != MethodCatalog.Length)
        {
            var members = MethodCatalog.PropertiesOf(receiver.Type.Name).Select(x => $"'{x.Name}'");

            scope.Invalid(
                location,
                receiver.Type.Name is "LocalDateTime" or "Date"
                    ? $"'{name}' is no member of a {receiver.TypeName}, which has {string.Join(", ", members)}"
                    : $"'{name}' is not a property of a value"
            );

            return null;
        }

        var length = Length(receiver, location);

        if (length is not null && oldForm is not null)
        {
            scope.Report(oldForm.Problem());
        }

        return length;
    }

    private Operand? Length(Operand receiver, LocationInfo location)
    {
        if (receiver.Type != GoodbType.String && !receiver.Type.IsBinary)
        {
            scope.Invalid(
                location,
                $"'Length' was of a String or a Bytes, not of a {receiver.TypeName}; write 'length(…)'"
            );

            return null;
        }

        var function = receiver.Type.IsBinary ? TextFunction.ByteLength : TextFunction.Length;

        return new Operand(new TextFunctionExpr(function, receiver.Sql), GoodbType.Int)
        {
            Absence = receiver.Absence,
        };
    }

    /// <summary>A function of the language over a text, or the length of a <c>Bytes</c> (105).</summary>
    public Operand? Function(FunctionExpression call, TextFunction function)
    {
        var looks = call.Arguments.Count > 1;
        var text = call.Arguments[0];

        if (
            looks
            && scope.ReportsSelfComparison(text, call.Arguments[1], call.Written, call.Location)
        )
        {
            return null;
        }

        var value = expressions.Translate(text, expected: null);

        if (value is null || looks && scope.RefusesMissing(value, call.Location))
        {
            return null;
        }

        var takesBytes = function == TextFunction.Length;

        if (value.Type != GoodbType.String && !(takesBytes && value.Type.IsBinary))
        {
            var taken = takesBytes ? "a String or a Bytes" : "a String";
            scope.Invalid(text.Location, $"'{call.Written}' takes {taken}, not a {value.TypeName}");

            return null;
        }

        if (looks)
        {
            return Search(call.Arguments[1], call.Written, function, value);
        }

        if (function is TextFunction.ToLower or TextFunction.ToUpper)
        {
            scope.Report(DiagnosticDescriptors.AsciiOnlyCase, call.Location, call.Written);
        }

        var written = value.Type.IsBinary ? TextFunction.ByteLength : function;

        return new Operand(
            new TextFunctionExpr(written, value.Sql),
            takesBytes ? GoodbType.Int : GoodbType.String
        )
        {
            Absence = value.Absence,
        };
    }

    public Operand? Call(CallExpression call)
    {
        if (call.Method == "Length")
        {
            return LengthCall(call);
        }

        var function = MethodCatalog.TextFunctions.TryGetValue(call.Method, out var named)
            ? named
            : (TextFunction?)null;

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

        if (call.OldForm is { } old)
        {
            scope.Report(old.Problem());
        }

        return looks
            ? Search(call.Arguments[0], call.Method, known, receiver)
            : Transformed(call, known, receiver);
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

    private Operand? Search(
        Expression written,
        string name,
        TextFunction function,
        Operand receiver
    )
    {
        var argument = expressions.Sought(written, GoodbType.String);

        if (argument is null)
        {
            return null;
        }

        if (!argument.Type.IsText)
        {
            scope.Invalid(
                written.Location,
                $"'{name}' looks for a text, not for a {argument.TypeName}"
            );

            return null;
        }

        return new Operand(
            new TextFunctionExpr(function, receiver.Sql, argument.Sql),
            GoodbType.Bool
        )
        {
            Absence = receiver.Absence | argument.Absence,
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
            Absence = receiver.Absence,
        };
    }

    public Operand? Like(LikeExpression like)
    {
        var operand = expressions.Sought(like.Operand, expected: null);

        if (operand is null)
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
            Absence = operand.Absence,
        };
    }
}
