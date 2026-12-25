using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The functions that compute with the <c>TEXT</c> a <c>Decimal</c> is stored as, which the generated SQL calls
/// where SQLite's own operators would use floating point. A NULL operand gives NULL; a division by zero, or a text
/// that is no number, fails the statement.
/// </summary>
internal static class DecimalFunctions
{
    public static void Register(SqliteConnection connection)
    {
        Binary(connection, "goodb_decimal_add", static (left, right) => left + right);
        Binary(connection, "goodb_decimal_sub", static (left, right) => left - right);
        Binary(connection, "goodb_decimal_mul", static (left, right) => left * right);
        Binary(connection, "goodb_decimal_div", static (left, right) => left / right);
        Binary(connection, "goodb_decimal_mod", static (left, right) => left % right);

        Create(
            connection,
            "goodb_decimal_neg",
            arguments: 1,
            static (context, _, arguments) =>
                Answer(context, arguments, static values => -values[0])
        );

        Create(
            connection,
            "goodb_decimal_fit",
            arguments: 1,
            static (context, _, arguments) =>
                Answer(context, arguments, static values => values[0].Fitted())
        );
    }

    private static void Binary(
        SqliteConnection connection,
        string name,
        Func<ExactDecimal, ExactDecimal, ExactDecimal> compute
    ) =>
        Create(
            connection,
            name,
            arguments: 2,
            static (context, compute, arguments) =>
                Answer(
                    context,
                    arguments,
                    values =>
                        ((Func<ExactDecimal, ExactDecimal, ExactDecimal>)compute)(
                            values[0],
                            values[1]
                        )
                ),
            compute
        );

    private static void Create(
        SqliteConnection connection,
        string name,
        int arguments,
        delegate_function_scalar function,
        object? state = null
    )
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            arguments,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            state,
            function
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // SQLite calls this from native code, so whatever goes wrong becomes the error of the statement.
    private static void Answer(
        sqlite3_context context,
        sqlite3_value[] arguments,
        Func<ExactDecimal[], ExactDecimal> compute
    )
    {
        try
        {
            var values = new ExactDecimal[arguments.Length];

            for (var i = 0; i < arguments.Length; i++)
            {
                if (raw.sqlite3_value_type(arguments[i]) == raw.SQLITE_NULL)
                {
                    raw.sqlite3_result_null(context);
                    return;
                }

                if (!ExactDecimal.TryParse(raw.sqlite3_value_blob(arguments[i]), out values[i]))
                {
                    raw.sqlite3_result_error(context, "a Decimal operand is not a number");
                    return;
                }
            }

            raw.sqlite3_result_text(context, compute(values).ToString());
        }
        catch (DivideByZeroException)
        {
            raw.sqlite3_result_error(context, "division by zero");
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }
}
