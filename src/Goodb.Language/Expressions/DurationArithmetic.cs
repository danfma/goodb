using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// An instant with a duration (126): <c>seconds(n)</c>, <c>minutes(n)</c> or <c>hours(n)</c>, which is no value and stands only
/// beside the instant that it moves.
/// </summary>
internal sealed class DurationArithmetic(PredicateScope scope, PredicateTranslator expressions)
{
    // No function of the language, and told apart because it is the one that is looked for.
    private const string Days = "days";

    /// <summary>The duration that a side of an operation is, or null for a value.</summary>
    public FunctionExpression? Find(Expression written) =>
        written.Unwrapped is FunctionExpression call && (IsDuration(call) || IsCallOfDays(call))
            ? call
            : null;

    public bool HasOne(ArithmeticExpression written) =>
        Find(written.Right) is not null || Find(written.Left) is not null;

    public Operand? Combine(ArithmeticExpression written, GoodbType? expected)
    {
        if (Find(written.Right) is not { } duration)
        {
            return RefusedOnTheLeft(written, Find(written.Left)!);
        }

        if (Find(written.Left) is { } other)
        {
            return Refused(
                written.Location,
                $"two durations are not put together; give each to the instant, as in 'at {Symbol(written)} {TextOf(other)} {Symbol(written)} {TextOf(duration)}'"
            );
        }

        var hint = expected is { } type && TakesDuration(type) ? expected : null;

        return expressions.Hinted(written.Left, hint) is { } instant
            ? Moved(
                instant,
                DateArithmetic.TextOf(written.Left),
                written.Operator,
                duration,
                written.Location
            )
            : null;
    }

    /// <summary>A member that is an instant, <c>+=</c> or <c>-=</c> a duration.</summary>
    public Operand? Compound(
        Operand target,
        string member,
        ArithmeticOperator operation,
        FunctionExpression duration,
        LocationInfo location
    ) => Moved(target, member, operation, duration, location);

    /// <summary>Refuses a duration that no instant is beside.</summary>
    public Operand? Alone(FunctionExpression call) =>
        Refused(
            call.Location,
            $"'{TextOf(call)}' is a duration, which is no value by itself: it is added to a DateTime or a LocalDateTime, or taken from one, as in 'at + {TextOf(call)}'"
        );

    private Operand? Moved(
        Operand instant,
        string text,
        ArithmeticOperator operation,
        FunctionExpression duration,
        LocationInfo location
    )
    {
        if (Problem(instant, text, operation, duration) is { } problem)
        {
            return Refused(location, problem);
        }

        var function = LanguageFunctions.Find(duration.Name)!;

        if (!expressions.TakesAsMany(duration, function) || Count(duration) is not { } count)
        {
            return null;
        }

        return new Operand(
            new ArithmeticExpr(instant.Sql, operation, count.Sql, instant.Type)
            {
                Unit = function.Duration,
                IsHeldBySchema = scope.IsHeldBySchema,
            },
            instant.Type
        )
        {
            Absence = instant.Absence | count.Absence,
        };
    }

    private Operand? Count(FunctionExpression duration)
    {
        var written = duration.Arguments[0];

        if (expressions.Hinted(written, GoodbType.Int) is not { } count)
        {
            return null;
        }

        return count.Type.Name is "Int" or "Short"
            ? count
            : Refused(
                written.Location,
                $"'{duration.Written}' takes a whole number, an Int or a Short, and not a {count.TypeName}"
            );
    }

    private static string? Problem(
        Operand instant,
        string text,
        ArithmeticOperator operation,
        FunctionExpression duration
    )
    {
        var symbol = ArithmeticTranslator.Symbol(operation);

        if (operation is not (ArithmeticOperator.Add or ArithmeticOperator.Subtract))
        {
            return $"'{symbol}' does not take a duration, which is only added to a DateTime or a LocalDateTime, or taken from one; compute the number inside it, as in '{duration.Written}({CountOf(duration)} {symbol} 2)'";
        }

        return TakesDuration(instant.Type)
            ? ProblemOfDays(instant.Type, text, symbol, duration)
            : ProblemOfInstant(instant, text, symbol, duration);
    }

    // What the duration is beside is no instant.
    private static string ProblemOfInstant(
        Operand instant,
        string text,
        string symbol,
        FunctionExpression duration
    )
    {
        var count = CountOf(duration);

        if (instant.Type == GoodbType.Date)
        {
            return duration.Name == Days
                ? $"a Date takes the number of days alone; write '{text} {symbol} {count}'"
                : $"a Date has no time, and takes days alone, as in '{text} {symbol} 1'; for an instant of that day write 'datetime({text}, \"00:00\", zone) {symbol} {TextOf(duration)}'";
        }

        return instant.Type.Name == "Time"
            ? $"'{symbol}' does not take a Time and a duration, which could go past midnight; compute it in C#, and give it as a parameter"
            : $"'{symbol}' takes a duration beside a DateTime or a LocalDateTime, and not a {instant.TypeName}";
    }

    private static string? ProblemOfDays(
        GoodbType instant,
        string text,
        string symbol,
        FunctionExpression duration
    )
    {
        if (duration.Name != Days)
        {
            return null;
        }

        return instant == GoodbType.DateTime
            ? "there is no 'days(…)': a day of an instant has 23 or 25 hours where the clocks change; write 'datetime(day + 1, \"00:00\", zone)' over the Date of the place, or 'hours(…)' for a fixed length"
            : $"there is no 'days(…)'; a day of a LocalDateTime is 24 hours, so write '{text} {symbol} hours(24)'";
    }

    private Operand? RefusedOnTheLeft(ArithmeticExpression written, FunctionExpression duration)
    {
        if (written.Operator is not (ArithmeticOperator.Add or ArithmeticOperator.Subtract))
        {
            return Refused(
                written.Location,
                $"'{Symbol(written)}' does not take a duration; compute the number inside it, as in '{duration.Written}({CountOf(duration)} {Symbol(written)} 2)'"
            );
        }

        if (expressions.Hinted(written.Right, hint: null) is not { } other)
        {
            return null;
        }

        var text = DateArithmetic.TextOf(written.Right);

        return TakesDuration(other.Type)
            ? Refused(
                written.Location,
                written.Operator == ArithmeticOperator.Add
                    ? $"the {other.Type} is on the left of the duration; write '{text} + {TextOf(duration)}'"
                    : $"a {other.Type} is not taken from a duration; write '{text} - {TextOf(duration)}' for the instant before it"
            )
            : Refused(
                written.Location,
                $"'{Symbol(written)}' does not take a duration and a {other.TypeName}: a duration is added to a DateTime or a LocalDateTime on its left, or taken from one"
            );
    }

    private Operand? Refused(LocationInfo location, string problem)
    {
        scope.Invalid(location, problem);

        return null;
    }

    private bool IsDuration(FunctionExpression call) =>
        call.Library == LanguageFunctions.Library
        && LanguageFunctions.Find(call.Name) is { Duration: not null }
        && !(call.IsNamedAlone && scope.DeclaresFunction(call.Name));

    private bool IsCallOfDays(FunctionExpression call) =>
        call.Name == Days
        && call.Arguments.Count == 1
        && (
            call.Library == LanguageFunctions.Library
            || call is { Library: null, UsesColons: false } && !scope.DeclaresFunction(Days)
        );

    private static bool TakesDuration(GoodbType type) =>
        type == GoodbType.DateTime || type == GoodbType.LocalDateTime;

    private static string Symbol(ArithmeticExpression written) =>
        ArithmeticTranslator.Symbol(written.Operator);

    private static string TextOf(FunctionExpression duration) =>
        $"{duration.Written}({CountOf(duration)})";

    private static string CountOf(FunctionExpression duration) =>
        duration.Arguments.Count > 0 ? DateArithmetic.TextOf(duration.Arguments[0]) : "n";
}
