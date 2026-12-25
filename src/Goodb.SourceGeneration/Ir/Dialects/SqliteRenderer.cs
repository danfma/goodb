using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The SQLite dialect renderer (005 D5–D10): double-quoted identifiers, named <c>@pN</c> placeholders
/// (Microsoft.Data.Sqlite binds by name — reliable regardless of order), no <c>::</c> casts, type affinities
/// (TEXT/INTEGER/REAL/BLOB), <c>ILIKE</c> → <c>LIKE</c>, and no schema concept — a module schema is folded
/// into the table name (<c>"app"."user"</c> → <c>"app.user"</c>) and <c>CREATE SCHEMA</c> renders to nothing.
/// <c>RETURNING</c> is kept (SQLite ≥ 3.35).
/// </summary>
internal sealed class SqliteRenderer : SqlDialectRendererBase
{
    private const string DecimalCollation = "goodb_decimal";

    // Matches InstantLiteral.Sql and LocalDateTimeLiteral.Sql. It cannot match inside a string literal, where every quote is doubled.
    private const string TimestampPattern =
        @"TIMESTAMP (?:WITH TIME ZONE )?'(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{6}|-?infinity)(?:\+00)?'";

    // Matches DateLiteral.Sql and TimeLiteral.Sql, on the same terms.
    private const string DatePattern = @"DATE '(\d{4}-\d\d-\d\d|-?infinity)'";

    private const string TimePattern = @"TIME '(\d\d:\d\d:\d\d)(\.\d{6})?'";

    // How SQLite stores DateTime.MinValue and MaxValue, and the date of each: PostgreSQL holds them as -infinity
    // and infinity.
    private const string FirstMicrosecond = "0001-01-01 00:00:00.000000";

    private const string LastMicrosecond = "9999-12-31 23:59:59.999999";

    private const string FirstDate = "0001-01-01";

    private const string LastDate = "9999-12-31";

    public static readonly SqliteRenderer Instance = new();

    public override string EnumMember => "Sqlite";

    public override bool RendersCreateSchema => false;

    // SQLite cannot add a constraint to a table that exists.
    protected override bool DeclaresForeignKeysInTable => true;

    public override string Quote(string identifier) => "\"" + identifier + "\"";

    // SQLite has no schemas: fold the module schema into a single prefixed, quoted table identifier.
    public override string QualifyTable(TableRef table) => Quote(TableName(table));

    /// <summary>The name of the table of a module schema, which SQLite compares ignoring case.</summary>
    // A name from db("…") is the whole name. A module name holds no dot, so otherwise the first one always separates
    // the module from the entity (027).
    public static string TableName(TableRef table) =>
        table.Schema is null || table.IsNameExplicit ? table.Name : table.Schema + "." + table.Name;

    protected override string RenderTableExists(TableExistsStatement exists) => string.Empty;

    protected override string Placeholder(int index) =>
        "@p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public override string ParameterCast(string dslType) => string.Empty;

    // A Decimal is TEXT, to keep its 28 digits; the provider registers this collation on every connection.
    public override string Collation(string? dslType) =>
        dslType == "Decimal" ? " COLLATE " + DecimalCollation : string.Empty;

    protected override string NativeFunc(string func) =>
        func switch
        {
            // The fixed format of SqliteDateTimeText; SQLite's clock stops at the millisecond.
            "now" => "strftime('%Y-%m-%d %H:%M:%f000', 'now')",
            _ => func + "()",
        };

    protected override string MapOperator(string op) =>
        string.Equals(op, "ILIKE", System.StringComparison.Ordinal) ? "LIKE" : op;

    // A date and time is stored as bare text, so its literal drops the type and offset PostgreSQL needs.
    protected override string RenderConstraint(ConstraintDef constraint) =>
        constraint.Kind == ConstraintIrKind.Check
            ? BareLiterals(base.RenderConstraint(constraint))
            : base.RenderConstraint(constraint);

    private static string BareLiterals(string check)
    {
        var moments = Regex.Replace(check, TimestampPattern, BareText);
        var dates = Regex.Replace(moments, DatePattern, BareDate);

        return Regex.Replace(dates, TimePattern, BareTime);
    }

    // SQLite holds seven digits of a fraction of a second.
    private static string BareTime(Match time)
    {
        var fraction = time.Groups[2].Value;

        return "'" + time.Groups[1].Value + (fraction.Length > 0 ? fraction + "0" : "") + "'";
    }

    private static string BareText(Match timestamp) =>
        Quoted(timestamp.Groups[1].Value, FirstMicrosecond, LastMicrosecond);

    private static string BareDate(Match date) => Quoted(date.Groups[1].Value, FirstDate, LastDate);

    private static string Quoted(string text, string first, string last) =>
        text switch
        {
            "-infinity" => "'" + first + "'",
            "infinity" => "'" + last + "'",
            _ => "'" + text + "'",
        };

    // SQLite has neither arrays nor lateral subqueries. One subquery builds every column in the same pass, which
    // keeps them aligned, as [[column 0], [column 1], ...] in the first ordinal; the others are only reserved.
    protected override IReadOnlyList<string> RenderCollection(CollectionItem collection)
    {
        var columns = collection.Columns.Select(x => "json_group_array(" + RenderExpr(x) + ")");

        var sb = new StringBuilder("(SELECT json_array(")
            .Append(string.Join(", ", columns))
            .Append(')');

        AppendSource(sb, collection.From, collection.Joins);
        AppendWhere(sb, collection.Where);
        sb.Append(')');

        return [sb.ToString(), .. Enumerable.Repeat("NULL", collection.Columns.Count - 1)];
    }

    public override string DynamicPlaceholderExpr(string indexExpr) =>
        "\"@p\" + "
        + indexExpr
        + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";

    // GoodbQL value type → SQLite column affinity (005 D6). Falls back to TEXT.
    private static readonly Dictionary<string, string> SqlMap = new(System.StringComparer.Ordinal)
    {
        ["String"] = "TEXT",
        ["Char"] = "TEXT",
        ["Byte"] = "INTEGER",
        ["Short"] = "INTEGER",
        ["Int"] = "INTEGER",
        ["Long"] = "INTEGER",
        ["Float"] = "REAL",
        ["Double"] = "REAL",
        ["Decimal"] = "TEXT COLLATE " + DecimalCollation,
        ["Bool"] = "INTEGER",
        ["Uuid"] = "TEXT",
        ["DateTime"] = "TEXT",
        ["LocalDateTime"] = "TEXT",
        ["Date"] = "TEXT",
        ["Time"] = "TEXT",
        ["Json"] = "TEXT",
        ["JsonText"] = "TEXT",
    };

    public override string TypeName(string dslType) =>
        SqlMap.TryGetValue(dslType, out var sql) ? sql : "TEXT";
}
