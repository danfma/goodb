using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The aggregates of <c>Decimal</c> columns (026), where SQLite's own would add and compare in floating point, or
/// compare text. As SQL's aggregates, they skip NULL; a sum of nothing is zero, and the others are NULL.
/// </summary>
internal static class DecimalAggregates
{
    public static void Register(SqliteConnection connection)
    {
        Create(
            connection,
            "goodb_decimal_sum",
            static (total, value) => total + value,
            static (total, _) => total,
            ofNothing: "0"
        );

        Create(
            connection,
            "goodb_decimal_avg",
            static (total, value) => total + value,
            static (total, count) => total / ExactDecimal.From(count),
            ofNothing: null
        );

        Create(
            connection,
            "goodb_decimal_min",
            static (least, value) => value.CompareTo(least) < 0 ? value : least,
            static (least, _) => least,
            ofNothing: null
        );

        Create(
            connection,
            "goodb_decimal_max",
            static (greatest, value) => value.CompareTo(greatest) > 0 ? value : greatest,
            static (greatest, _) => greatest,
            ofNothing: null
        );
    }

    private static void Create(
        SqliteConnection connection,
        string name,
        Func<ExactDecimal, ExactDecimal, ExactDecimal> accumulate,
        Func<ExactDecimal, long, ExactDecimal> conclude,
        string? ofNothing
    )
    {
        var handle = connection.Handle!;
        var aggregate = new Aggregate(accumulate, conclude, ofNothing);

        var result = raw.sqlite3_create_function(
            handle,
            name,
            1,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            aggregate,
            static (context, aggregate, arguments) =>
                Step(context, (Aggregate)aggregate, arguments[0]),
            static (context, aggregate) => Final(context, (Aggregate)aggregate)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // SQLite calls these from native code, so whatever goes wrong becomes the error of the statement.
    private static void Step(sqlite3_context context, Aggregate aggregate, sqlite3_value argument)
    {
        try
        {
            if (raw.sqlite3_value_type(argument) == raw.SQLITE_NULL)
            {
                return;
            }

            if (!ExactDecimal.TryParse(raw.sqlite3_value_blob(argument), out var value))
            {
                raw.sqlite3_result_error(context, "a Decimal operand is not a number");

                return;
            }

            context.state = context.state is Accumulation held
                ? new Accumulation(aggregate.Accumulate(held.Value, value), held.Count + 1)
                : new Accumulation(value, 1);
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }

    private static void Final(sqlite3_context context, Aggregate aggregate)
    {
        try
        {
            if (context.state is Accumulation held)
            {
                raw.sqlite3_result_text(
                    context,
                    aggregate.Conclude(held.Value, held.Count).ToString()
                );
            }
            else if (aggregate.OfNothing is { } nothing)
            {
                raw.sqlite3_result_text(context, nothing);
            }
            else
            {
                raw.sqlite3_result_null(context);
            }
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }

    private sealed record Aggregate(
        Func<ExactDecimal, ExactDecimal, ExactDecimal> Accumulate,
        Func<ExactDecimal, long, ExactDecimal> Conclude,
        string? OfNothing
    );

    private sealed record Accumulation(ExactDecimal Value, long Count);
}
