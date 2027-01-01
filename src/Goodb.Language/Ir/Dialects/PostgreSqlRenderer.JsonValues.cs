using System;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Ir.Dialects;

internal sealed partial class PostgreSqlRenderer
{
    // Exact IEEE 754 round-to-even halfway boundaries (089): strictly inside these bounds, CAST(numeric AS real/double)
    // neither underflows to 0 nor overflows to 22003, matching SQLite's IEEE 754 parsing bit for bit.
    private const string FloatMinSubnormalHalfExact =
        "7.00649232162408535461864791644958065640130970938257885878534141944895541342930300743319094181060791015625e-46";

    private const string FloatMaxOverflowHalfExact = "340282356779733661637539395458142568448";

    private const string DoubleMinSubnormalHalfExact =
        "2.4703282292062327208828439643411068618252990130716238221279284125033775363510437593264991818081799618989828234772285886546332835517796989819938739800539093906315035659515570226392290858392449105184435931802849936536152500319370457678249219365623669863658480757001585769269903706311928279558551332927834338409351978015531246597263579574622766465272827220056374006485499977096599470454020828166226237857393450736339007967761930577506740176324673600968951340535537458516661134223766678604162159680461914467291840300530057530849048765391711386591646239524912623653881879636239373280423891018672348497668235089863388587925628302755995657524455507255189313690836254779186948667994968324049705821028513185451396213837722826145437693412532098591327667236328125e-324";

    private const string DoubleMaxOverflowHalfExact =
        "179769313486231580793728971405303415079934132710037826936173778980444968292764750946649017977587207096330286416692887910946555547851940402630657488671505820681908902000708383676273854845817711531764475730270069855571366959622842914819860834936475292719074168444365510704342711559699508093042880177904174497792";

    // 089: nested CASE guarantees jsonb_typeof and numeric checks run before any narrowing cast, and '-> text' looks
    // up object fields only (never array positions). The path is bound once in a subquery so deep paths do not double.
    protected override string RenderJsonValue(JsonValueExpr json, string document)
    {
        var root = json.Document is ColumnExpr ? document : "(" + document + ")";
        var path = root + string.Concat(json.Keys.Select(x => " -> " + JsonKeyLiteral(x)));

        var extracted = json.Kind switch
        {
            JsonValueKind.String =>
                "CASE WHEN jsonb_typeof(\"__v\") = 'string' THEN \"__v\" #>> '{}' END",
            JsonValueKind.Bool =>
                "CASE WHEN jsonb_typeof(\"__v\") = 'boolean' THEN CAST(\"__v\" AS boolean) END",
            JsonValueKind.Byte => JsonIntegerExtraction("0", "255", "smallint"),
            JsonValueKind.Short => JsonIntegerExtraction("-32768", "32767", "smallint"),
            JsonValueKind.Int => JsonIntegerExtraction("-2147483648", "2147483647", "integer"),
            JsonValueKind.Long => JsonIntegerExtraction(
                "CAST('-9223372036854775808' AS numeric)",
                "CAST('9223372036854775807' AS numeric)",
                "bigint"
            ),
            JsonValueKind.Float => JsonRealExtraction(
                FloatMinSubnormalHalfExact,
                FloatMaxOverflowHalfExact,
                "real"
            ),
            JsonValueKind.Double => JsonRealExtraction(
                DoubleMinSubnormalHalfExact,
                DoubleMaxOverflowHalfExact,
                "double precision"
            ),
            JsonValueKind.Decimal => JsonDecimalExtraction(),
            _ => throw new NotSupportedException(
                $"Unsupported JSON value target kind '{json.Kind}'."
            ),
        };

        return $"(SELECT {extracted} FROM {Named(json.Document, path, "\"__v\"")} AS \"__json\")";
    }

    private static string JsonIntegerExtraction(string min, string max, string sqlType) =>
        "CASE WHEN jsonb_typeof(\"__v\") = 'number' THEN "
        + WholeWithin("\"__v\"", min, max, sqlType)
        + " END";

    // The number that 'source' is, where it is whole and within the range.
    private static string WholeWithin(string source, string min, string max, string sqlType) =>
        $"(SELECT CASE WHEN \"__n\" = trunc(\"__n\") AND \"__n\" >= {min} AND \"__n\" <= {max} "
        + $"THEN CAST(\"__n\" AS {sqlType}) END "
        + $"FROM (SELECT CAST({source} AS numeric) AS \"__n\") AS \"__num\")";

    private static string JsonRealExtraction(
        string minSubnormalHalf,
        string maxOverflowHalf,
        string sqlType
    ) =>
        "CASE WHEN jsonb_typeof(\"__v\") = 'number' THEN "
        + RealWithin("\"__v\"", minSubnormalHalf, maxOverflowHalf, sqlType)
        + " END";

    // The number that 'source' is, where the type has one that is neither infinite nor zero for it.
    private static string RealWithin(
        string source,
        string minSubnormalHalf,
        string maxOverflowHalf,
        string sqlType
    ) =>
        $"(SELECT CASE WHEN \"__n\" = 0 THEN CAST(0 AS {sqlType}) "
        + $"WHEN abs(\"__n\") > CAST('{minSubnormalHalf}' AS numeric) "
        + $"AND abs(\"__n\") < CAST('{maxOverflowHalf}' AS numeric) "
        + $"THEN CAST(\"__n\" AS {sqlType}) END "
        + $"FROM (SELECT CAST({source} AS numeric) AS \"__n\") AS \"__num\")";

    private static string JsonDecimalExtraction() =>
        "CASE WHEN jsonb_typeof(\"__v\") = 'number' THEN "
        + "(SELECT CASE WHEN \"__t\" = 0 THEN CAST(0 AS numeric) "
        + "WHEN scale(\"__t\") <= 28 AND abs(\"__t\") <= 79228162514264337593543950335 THEN "
        + "CASE WHEN abs(\"__t\") * CAST('1' || repeat('0', greatest(scale(\"__t\"), 0)) AS numeric) "
        + "<= 79228162514264337593543950335 THEN \"__t\" END END "
        + "FROM (SELECT trim_scale(CAST(\"__v\" AS numeric)) AS \"__t\") AS \"__dec\") END";

    // Keys with line breaks use E'...' so generated C# raw strings keep \r and \n exact on one line.
    private static string JsonKeyLiteral(string key)
    {
        if (key.IndexOf('\r') < 0 && key.IndexOf('\n') < 0)
        {
            return TextLiteral(key);
        }

        var escaped = key.Replace("\\", "\\\\")
            .Replace("'", "''")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n");

        return "E'" + escaped + "'";
    }
}
