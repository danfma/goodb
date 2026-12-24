using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The PostgreSQL dialect renderer: double-quoted identifiers, positional <c>$n</c> placeholders,
/// JSON casts, real <c>CREATE SCHEMA</c>, and PostgreSQL column types. Its output is byte-identical
/// to the pre-005 single static renderer (the regression guard for the dialect refactor).
/// </summary>
internal sealed class PostgreSqlRenderer : SqlDialectRendererBase
{
    public static readonly PostgreSqlRenderer Instance = new();

    public override string EnumMember => "PostgreSql";

    public override bool RendersCreateSchema => true;

    public override string Quote(string identifier) => "\"" + identifier + "\"";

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

    // PostgreSQL treats NULL as the largest value, the opposite of OrderBy.
    protected override string NullPlacement(bool descending) =>
        descending ? " NULLS LAST" : " NULLS FIRST";

    // The driver sends JSON as text, which PostgreSQL neither stores in nor compares with a JSON column.
    public override string ParameterCast(string dslType) =>
        dslType switch
        {
            "Json" => "::jsonb",
            "JsonText" => "::json",
            _ => string.Empty,
        };

    // The list travels as one array; an empty one is in nothing.
    protected override string RenderInList(
        string operand,
        string placeholder,
        bool negated,
        GoodbType elementType,
        GoodbType type
    )
    {
        var cast = ParameterCast(elementType);
        var list = cast.Length == 0 ? placeholder : placeholder + cast + "[]";

        return operand + (negated ? " <> ALL(" : " = ANY(") + list + ")";
    }

    // One typed array per column, taken from a lateral subquery that carries the collection's alias.
    protected override IReadOnlyList<string> RenderCollection(CollectionItem collection) =>
        [.. collection.Columns.Select((_, i) => Quote(collection.From.Alias) + "." + ArrayName(i))];

    // PostgreSQL evaluates a lateral subquery before LIMIT, so a paged statement chooses its page in a derived
    // table first (016 FR-021).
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
        ["Date"] = "date",
        ["Time"] = "time",
        ["Json"] = "jsonb",
        ["JsonText"] = "json",
    };

    public override string TypeName(string dslType) =>
        SqlMap.TryGetValue(dslType, out var sql) ? sql : "text";
}
