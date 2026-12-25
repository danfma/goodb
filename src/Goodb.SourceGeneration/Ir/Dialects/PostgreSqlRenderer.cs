using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The PostgreSQL dialect renderer: double-quoted identifiers, positional <c>$n</c> placeholders,
/// JSON casts, real <c>CREATE SCHEMA</c>, and PostgreSQL column types. Its output is byte-identical
/// to the pre-005 single static renderer (the regression guard for the dialect refactor).
/// </summary>
internal sealed class PostgreSqlRenderer : SqlDialectRendererBase
{
    public static readonly PostgreSqlRenderer Instance = new();

    /// <summary>
    /// The columns that PostgreSQL gives every table, which no other column may be named after; a quoted name is one
    /// of them only in this very case.
    /// </summary>
    public static readonly IReadOnlyCollection<string> SystemColumns = new HashSet<string>(
        System.StringComparer.Ordinal
    )
    {
        "ctid",
        "xmin",
        "xmax",
        "cmin",
        "cmax",
        "tableoid",
    };

    public override string EnumMember => "PostgreSql";

    public override bool RendersCreateSchema => true;

    // PostgreSQL asks for the right to create schemas before it looks whether the schema exists, which a role that
    // only uses `public` does not have.
    protected override string CreateSchema(string schema) =>
        schema == "public"
            ? "DO $goodb$ BEGIN IF to_regnamespace('public') IS NULL THEN CREATE SCHEMA \"public\"; END IF; END $goodb$"
            : base.CreateSchema(schema);

    protected override bool DeclaresForeignKeysInTable => false;

    public override string Quote(string identifier) => "\"" + identifier + "\"";

    protected override string RenderTableExists(TableExistsStatement exists)
    {
        var table = QualifyTable(exists.Table).Replace("'", "''");

        return "SELECT 1 WHERE to_regclass('" + table + "') IS NOT NULL";
    }

    // Feature 012: PostgreSQL has a native regex match operator (~), so a `regex` constraint becomes
    // a CHECK. SQLite has no native REGEXP and inherits the base (no enforcement).
    protected override string RenderRegexConstraint(ConstraintDef constraint)
    {
        var col = Quote(constraint.Columns[0]);
        var pattern = (constraint.CheckSql ?? string.Empty).Replace("'", "''");
        return "CONSTRAINT " + Quote(constraint.Name) + " CHECK (" + col + " ~ '" + pattern + "')";
    }

    protected override string Placeholder(int index) =>
        "$" + index.ToString(CultureInfo.InvariantCulture);

    // The driver sends JSON as text, which PostgreSQL neither stores in nor compares with a JSON column.
    public override string ParameterCast(string dslType) =>
        dslType switch
        {
            "Json" => "::jsonb",
            "JsonText" => "::json",
            _ => string.Empty,
        };

    // One typed array per column, taken from a lateral subquery that carries the collection's alias.
    protected override IReadOnlyList<string> RenderCollection(CollectionItem collection) =>
        [.. collection.Columns.Select((_, i) => Quote(collection.From.Alias) + "." + ArrayName(i))];

    // PostgreSQL evaluates a lateral subquery before LIMIT. Once the language can page, the page has to be chosen in
    // a derived table first, or every parent's children are aggregated and then discarded (018, "Out of scope").
    protected override void AppendCollections(StringBuilder sb, IReadOnlyList<SqlSelectItem> items)
    {
        foreach (var collection in items.OfType<CollectionItem>())
        {
            var arrays = collection.Columns.Select(
                (x, i) => "array_agg(" + RenderExpr(x) + ") AS " + ArrayName(i)
            );

            sb.Append(" CROSS JOIN LATERAL (SELECT ").Append(string.Join(", ", arrays));
            AppendSource(sb, collection.From, collection.Joins);
            AppendWhere(sb, collection.Where);
            sb.Append(") ").Append(Quote(collection.From.Alias));
        }
    }

    private static string ArrayName(int index) =>
        "c" + index.ToString(CultureInfo.InvariantCulture);

    protected override string NativeFunc(string func) =>
        func switch
        {
            "now" => "now()",
            _ => func + "()",
        };

    public override string DynamicPlaceholderExpr(string indexExpr) =>
        "\"$\" + "
        + indexExpr
        + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";

    // GoodbQL value type → PostgreSQL column type (FR-020). Falls back to text.
    private static readonly Dictionary<string, string> SqlMap = new(System.StringComparer.Ordinal)
    {
        ["String"] = "text",
        ["Char"] = "text",
        ["Byte"] = "smallint",
        ["Short"] = "smallint",
        ["Int"] = "integer",
        ["Long"] = "bigint",
        ["Float"] = "real",
        ["Double"] = "double precision",
        ["Decimal"] = "numeric",
        ["Bool"] = "boolean",
        ["Uuid"] = "uuid",
        ["DateTime"] = "timestamptz",
        ["LocalDateTime"] = "timestamp",
        ["Date"] = "date",
        ["Time"] = "time",
        ["Json"] = "jsonb",
        ["JsonText"] = "json",
    };

    public override string TypeName(string dslType) =>
        SqlMap.TryGetValue(dslType, out var sql) ? sql : "text";
}
