using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The SQLite dialect renderer (005 D5–D10): double-quoted identifiers, named <c>@pN</c> placeholders
/// (Microsoft.Data.Sqlite binds by name — reliable regardless of order), no <c>::</c> casts, type affinities
/// (TEXT/INTEGER/REAL/BLOB), <c>ILIKE</c> → <c>LIKE</c>, and no schema concept — a module schema is folded
/// into the table name (<c>"app"."user"</c> → <c>"app_user"</c>) and <c>CREATE SCHEMA</c> renders to nothing.
/// <c>RETURNING</c> is kept (SQLite ≥ 3.35).
/// </summary>
internal sealed class SqliteRenderer : SqlDialectRendererBase
{
    public static readonly SqliteRenderer Instance = new();

    public override string EnumMember => "Sqlite";

    public override bool RendersCreateSchema => false;

    public override string Quote(string identifier) => "\"" + identifier + "\"";

    // SQLite has no schemas: fold the module schema into a single prefixed, quoted table identifier.
    public override string QualifyTable(string? schema, string name) =>
        schema is null ? Quote(name) : Quote(schema + "_" + name);

    protected override string Placeholder(int index) =>
        "@p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public override string ParameterCast(string dslType) => string.Empty;

    protected override string NativeFunc(string func) =>
        func switch
        {
            "now" => "CURRENT_TIMESTAMP",
            _ => func + "()",
        };

    protected override string MapOperator(string op) =>
        string.Equals(op, "ILIKE", System.StringComparison.Ordinal) ? "LIKE" : op;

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
        ["Decimal"] = "TEXT",
        ["Bool"] = "INTEGER",
        ["Uuid"] = "TEXT",
        ["DateTime"] = "TEXT",
        ["Date"] = "TEXT",
        ["Time"] = "TEXT",
        ["Json"] = "TEXT",
        ["JsonText"] = "TEXT",
    };

    public override string TypeName(string dslType) =>
        SqlMap.TryGetValue(dslType, out var sql) ? sql : "TEXT";
}
