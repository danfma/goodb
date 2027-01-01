using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A <c>Date</c> with a number of days, and the days between two of them (117). No other type of a moment is computed with:
/// the number could be of days, hours or seconds.
/// </summary>
internal sealed class DateArithmetic(PredicateScope scope)
{
    /// <summary>Why no number is added to a moment that has a time.</summary>
    public const string UnknownUnit =
        ": the number could be of days, hours or seconds, and only a Date takes days";

    public Operand? Combine(Operand left, Operand right, ArithmeticExpression written)
    {
        var problem = Problem(
            new WrittenSide(left.Type, TextOf(written.Left)),
            written.Operator,
            new WrittenSide(right.Type, TextOf(written.Right))
        );

        return problem is null
            ? Computed(left, written.Operator, right)
            : Refused(written.Location, problem);
    }

    /// <summary>A member that is a <c>Date</c>, <c>+=</c> or <c>-=</c> a number of days.</summary>
    public Operand? Compound(
        Operand target,
        ArithmeticOperator operation,
        Operand days,
        LocationInfo location
    )
    {
        if (!IsWhole(days.Type))
        {
            return Refused(
                location,
                $"a Date takes a number of days, an Int or a Short, and not a {days.TypeName}"
            );
        }

        // One value, as the right side of any other '-=' is.
        var amount =
            days.Sql is ArithmeticExpr ? days with { Sql = new GroupExpr(days.Sql) } : days;

        return Computed(target, operation, amount);
    }

    private Operand? Refused(LocationInfo location, string problem)
    {
        scope.Invalid(location, problem);

        return null;
    }

    /// <summary>Whether the operation is of <see cref="Combine"/>, and not the rules of numbers and texts.</summary>
    public static bool Judges(Operand left, Operand right) =>
        (left.Type.IsTemporal && (right.Type.IsTemporal || right.Type.IsNumeric))
        || (right.Type.IsTemporal && left.Type.IsNumeric);

    /// <summary>The type that a literal takes beside a <c>Date</c>: a text is a date, and a number is of days.</summary>
    public static GoodbType HintBesideDate(Expression other) =>
        other.Unwrapped is LiteralExpression { Kind: LiteralKind.Text }
            ? GoodbType.Date
            : GoodbType.Int;

    private static Operand Computed(Operand left, ArithmeticOperator operation, Operand right)
    {
        var type = right.Type == GoodbType.Date ? GoodbType.Int : GoodbType.Date;

        return new Operand(
            new ArithmeticExpr(left.Sql, operation, right.Sql, type) { IsOfDays = true },
            type
        )
        {
            Absence = left.Absence | right.Absence,
        };
    }

    private static string? Problem(
        WrittenSide left,
        ArithmeticOperator operation,
        WrittenSide right
    ) =>
        left.HasTime || right.HasTime
            ? ProblemOfTime(left, operation, right)
            : ProblemOfDate(left, operation, right);

    private static string ProblemOfTime(
        WrittenSide left,
        ArithmeticOperator operation,
        WrittenSide right
    )
    {
        var symbol = ArithmeticTranslator.Symbol(operation);
        var moment = left.HasTime ? left : right;

        if (!IsSumOrDifference(operation))
        {
            return $"'{symbol}' does not take a {moment.Type}";
        }

        if (!left.Type.IsTemporal || !right.Type.IsTemporal)
        {
            var number = left.HasTime ? right : left;

            var advice =
                AdviceOfNumber(moment.Type, moment.Text, symbol, number.Type, number.Text)
                + (IsWhole(number.Type) ? OrOfDays(moment, symbol, number) : string.Empty);

            return $"'{symbol}' does not take a {moment.Type}{UnknownUnit}{advice}";
        }

        var refused = $"'{symbol}' does not take a {left.Type} and a {right.Type}";

        return operation == ArithmeticOperator.Add
            ? refused
            : $"{refused}: a difference could be of days, hours or seconds, and only two Date have one, in days"
                + Advice(left, symbol, right);
    }

    private static string? ProblemOfDate(
        WrittenSide left,
        ArithmeticOperator operation,
        WrittenSide right
    )
    {
        if (!IsSumOrDifference(operation))
        {
            return $"'{ArithmeticTranslator.Symbol(operation)}' does not take a Date, which takes '+' and '-' with a number of "
                + "days, and '-' with another Date";
        }

        var isSum = operation == ArithmeticOperator.Add;

        if (left.Type.IsTemporal && right.Type.IsTemporal)
        {
            return isSum
                ? $"'+' does not take two Date; write '{left.Text} - {right.Text}' for the days between them"
                : null;
        }

        if (right.Type.IsTemporal)
        {
            return isSum
                ? $"the Date is on the left of the number of days; write '{right.Text} + {left.Text}'"
                : $"a Date is not taken from a number; write '{right.Text} - {left.Text}' for the day that many days before";
        }

        return IsWhole(right.Type)
            ? null
            : $"a Date takes a number of days, an Int or a Short, and not a {right.Type}";
    }

    private static bool IsSumOrDifference(ArithmeticOperator operation) =>
        operation is ArithmeticOperator.Add or ArithmeticOperator.Subtract;

    private static bool IsWhole(GoodbType type) => type.Name is "Int" or "Short";

    /// <summary>How a number beside an instant says what it counts (126); a Time takes no duration.</summary>
    public static string AdviceOfNumber(
        GoodbType moment,
        string text,
        string symbol,
        GoodbType type,
        string number
    ) =>
        moment.Name == "Time" ? "; compute it in C#, and give it as a parameter"
        : !IsWhole(type)
            ? $"; give it as an Int or a Short, in 'seconds(…)', 'minutes(…)' or 'hours(…)'"
        : $"; write '{text} {symbol} minutes({number})', or 'hours' or 'seconds'";

    private static string OrOfDays(WrittenSide moment, string symbol, WrittenSide number) =>
        moment.Type.Name == "Time"
            ? string.Empty
            : $", or '{moment.Day} {symbol} {number.Text}' for days";

    // A Time has no day, and what the number is of has to be said in C#.
    private static string Advice(WrittenSide left, string symbol, WrittenSide right) =>
        left.Type.Name == "Time" || right.Type.Name == "Time"
            ? "; compute it in C#, and give it as a parameter"
            : $"; write '{left.Day} {symbol} {right.Day}'";

    /// <summary>How a side is written, as a message shows it.</summary>
    public static string TextOf(Expression written) =>
        written switch
        {
            ParameterExpression parameter => parameter.Name,
            _ when ExpressionText.IsWritable(written) => ExpressionText.Of(written),
            _ => "…",
        };

    /// <summary>A side of the operation: its type, and how it is written.</summary>
    private readonly record struct WrittenSide(GoodbType Type, string Text)
    {
        public bool HasTime => Type.IsTemporal && Type != GoodbType.Date;

        /// <summary>How its day is written.</summary>
        public string Day =>
            Type.Name switch
            {
                "DateTime" => $"({Text} in zone tz).date",
                "LocalDateTime" => Text + ".date",
                _ => Text,
            };
    }
}
