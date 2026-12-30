using System;

namespace Goodb.SourceGeneration.Ir.Dialects;

// 'value as String' and 'text as Type' (092). A text is looked at before it is cast, by nested CASE as in a Json, so that
// no text fails the statement. The patterns are those of the functions of SQLite (TextValueFunctions of the provider).
internal sealed partial class PostgreSqlRenderer
{
    private const string Text = "\"__t\"";

    // As many characters as a Double needs for all of its digits, so that numeric holds what is cast to it.
    private const int LongestReal = 1100;

    private const string DecimalPattern = "^-?(0|[1-9][0-9]{0,28})([.][0-9]{1,28})?$";
    private const string RealPattern = "^-?(0|[1-9][0-9]*)([.][0-9]+)?$";
    private const string NegativeZeroPattern = "^-0([.]0+)?$";

    private const string UuidPattern = "^[0-9a-f]{8}-([0-9a-f]{4}-){3}[0-9a-f]{12}$";

    private const string DatePattern = "^[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])$";

    protected override string RenderTextCast(TextCastExpr cast, string operand) =>
        cast.ReadsText ? ReadText(cast, operand) : WriteText(cast, operand);

    // A column of another type holds the same value in another form: a numeric may have a point, and a text upper case.
    // So may what is computed from one.
    private string WriteText(TextCastExpr cast, string operand)
    {
        var hasOwnType =
            cast.Operand is ParamExpr || StoredColumn.Of(cast.Operand) is { ColumnType: null };

        if (cast.From.Name == "Uuid")
        {
            return hasOwnType ? AsText(operand) : "lower(" + AsText(operand) + ")";
        }

        return AsText(hasOwnType ? operand : RenderCast(operand, cast.From, cast.From));
    }

    private static string AsText(string sql) => "CAST(" + sql + " AS text)";

    private static string ReadText(TextCastExpr cast, string operand)
    {
        var value = cast.To.Name switch
        {
            "Byte" => TextAsWhole("0", "255", "smallint"),
            "Short" => TextAsWhole("-32768", "32767", "smallint"),
            "Int" => TextAsWhole("-2147483648", "2147483647", "integer"),
            "Long" => TextAsWhole(
                "CAST('-9223372036854775808' AS numeric)",
                "CAST('9223372036854775807' AS numeric)",
                "bigint"
            ),
            "Float" => TextAsReal(FloatMinSubnormalHalfExact, FloatMaxOverflowHalfExact, "real"),
            "Double" => TextAsReal(
                DoubleMinSubnormalHalfExact,
                DoubleMaxOverflowHalfExact,
                "double precision"
            ),
            "Decimal" => TextAsDecimal(),
            "Uuid" => $"CASE WHEN {Text} ~ '{UuidPattern}' THEN CAST({Text} AS uuid) END",
            "Bool" => $"CASE {Text} WHEN 'true' THEN true WHEN 'false' THEN false END",
            "Date" => TextAsDate(),
            _ => throw new NotSupportedException($"No text is read as '{cast.To}'."),
        };

        var text = StoredColumn.Of(cast.Operand)?.ColumnType is null ? operand : AsText(operand);

        return $"(SELECT {value} FROM (SELECT {text} AS {Text}) AS \"__text\")";
    }

    private static string TextAsWhole(string min, string max, string sqlType) =>
        $"CASE WHEN {Text} ~ '^(0|-?[1-9][0-9]{{0,18}})$' THEN {WholeWithin(Text, min, max, sqlType)} END";

    private static string TextAsReal(
        string minSubnormalHalf,
        string maxOverflowHalf,
        string sqlType
    ) =>
        $"CASE WHEN octet_length({Text}) <= {LongestReal} THEN "
        + $"CASE WHEN {Text} ~ '{RealPattern}' AND {Text} !~ '{NegativeZeroPattern}' THEN "
        + RealWithin(Text, minSubnormalHalf, maxOverflowHalf, sqlType)
        + " END END";

    // The zeros at the end stay, as they do in a Decimal of C#.
    private static string TextAsDecimal() =>
        $"CASE WHEN {Text} ~ '{DecimalPattern}' AND {Text} !~ '{NegativeZeroPattern}' THEN "
        + "(SELECT CASE WHEN abs(\"__n\") * CAST('1' || repeat('0', scale(\"__n\")) AS numeric) "
        + "<= 79228162514264337593543950335 THEN \"__n\" END "
        + $"FROM (SELECT CAST({Text} AS numeric) AS \"__n\") AS \"__num\") END";

    // The day is counted from the first of the month, which there always is, and is none where that leaves the month.
    private static string TextAsDate() =>
        $"CASE WHEN {Text} ~ '{DatePattern}' AND {Text} !~ '^0000' THEN "
        + $"(SELECT CASE WHEN extract(month FROM \"__d\") = CAST(substr({Text}, 6, 2) AS integer) THEN \"__d\" END "
        + $"FROM (SELECT CAST(substr({Text}, 1, 8) || '01' AS date) + (CAST(substr({Text}, 9, 2) AS integer) - 1) "
        + "AS \"__d\") AS \"__day\") END";
}
