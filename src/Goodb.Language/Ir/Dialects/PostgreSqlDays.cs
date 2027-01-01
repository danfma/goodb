using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>A date with a number of days, and the days between two dates, as PostgreSQL computes them (117).</summary>
internal static class PostgreSqlDays
{
    // PostgreSQL goes on with the year 10000 and with the years before Christ, which C# does not have, and no expression
    // raises an error. But it refuses a date out of its own range, so a result is moved up until only one after 9999-12-30
    // leaves that range, then down until only one before 0001-01-02 does, and then back. 'infinity' is moved by nothing.
    private const string WithinTheCalendar = " + 2142110010 - 2143831437 + 1721427";

    /// <summary>The operation over its two sides, already written.</summary>
    public static string Of(ArithmeticExpr arithmetic, string left, string right)
    {
        var written = left + " " + ArithmeticTranslator.Symbol(arithmetic.Operator) + " " + right;

        return arithmetic.Type == GoodbType.Int ? written : written + WithinTheCalendar;
    }
}
