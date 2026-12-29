using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The PostgreSQL dialect renderer: double-quoted identifiers, positional <c>$n</c> placeholders,
/// JSON casts, real <c>CREATE SCHEMA</c>, PostgreSQL column types, and the placement of NULL in an
/// <c>ORDER BY</c>.
/// </summary>
internal sealed partial class PostgreSqlRenderer : SqlDialectRendererBase
{
    private const string KeyTwice =
        "Goodb: a key is twice in the list of an insert that updates on conflict";

    // Exact IEEE 754 round-to-even halfway boundaries (089): strictly inside these bounds, CAST(numeric AS real/double)
    // neither underflows to 0 nor overflows to 22003, matching SQLite's IEEE 754 parsing bit for bit.
    private const string FloatMinSubnormalHalfExact =
        "7.00649232162408535461864791644958065640130970938257885878534141944895541342930300743319094181060791015625e-46";

    private const string FloatMaxOverflowHalfExact = "340282356779733661637539395458142568448";

    private const string DoubleMinSubnormalHalfExact =
        "2.4703282292062327208828439643411068618252990130716238221279284125033775363510437593264991818081799618989828234772285886546332835517796989819938739800539093906315035659515570226392290858392449105184435931802849936536152500319370457678249219365623669863658480757001585769269903706311928279558551332927834338409351978015531246597263579574622766465272827220056374006485499977096599470454020828166226237857393450736339007967761930577506740176324673600968951340535537458516661134223766678604162159680461914467291840300530057530849048765391711386591646239524912623653881879636239373280423891018672348497668235089863388587925628302755995657524455507255189313690836254779186948667994968324049705821028513185451396213837722826145437693412532098591327667236328125e-324";

    private const string DoubleMaxOverflowHalfExact =
        "179769313486231580793728971405303415079934132710037826936173778980444968292764750946649017977587207096330286416692887910946555547851940402630657488671505820681908902000708383676273854845817711531764475730270069855571366959622842914819860834936475292719074168444365510704342711559699508093042880177904174497792";

    protected override (string Source, IReadOnlyList<string> Values) InsertedRows(
        InsertStatement insert,
        InsertedRows rows
    )
    {
        var (source, values) = base.InsertedRows(insert, rows);

        // 083 FR-023: when 'else update' has an 'if' condition, PostgreSQL only raises 21000 if a stored row is
        // updated twice, so a list with a duplicate key where the condition refuses one or both items would silently
        // succeed. Count items per conflict key explicitly before writing.
        if (insert.OnConflict is not { Update.Condition: not null } conflict)
        {
            return (source, values);
        }

        var key = conflict.Key.Select(x => ColumnPosition(insert.Columns, x)).ToList();

        if (key.Count == 0 || key.Contains(-1))
        {
            return (source, values);
        }

        var columnsByName = conflict.Columns.ToDictionary(x => x.Column, StringComparer.Ordinal);

        var isInIndex = conflict.Condition is { } condition
            ? "(" + IndexCondition(condition) + ") IS TRUE"
            : null;

        if (isInIndex is not null)
        {
            source = NamedAsTheTable(insert, conflict, source, values);
            values = [.. insert.Columns.Select(Quote)];
        }

        var parts = key.Select(index =>
                isInIndex is not null
                    ? values[index]
                    : CastToStoredType(values[index], columnsByName, insert.Columns[index])
            )
            .ToList();

        var counted = isInIndex is null ? parts : [.. parts, isInIndex];

        var conflicts = parts
            .Select(x => x + " IS NOT NULL")
            .Concat(isInIndex is null ? [] : [isInIndex]);

        var first = key[0];

        return (
            source,
            [
                .. values.Select(
                    (x, i) =>
                        i == first
                            ? $"CASE WHEN count(*) OVER (PARTITION BY {string.Join(", ", counted)}) > 1"
                                + $" AND {string.Join(" AND ", conflicts)}"
                                + $" THEN {RenderMismatch(KeyTwice, x)} ELSE {x} END"
                            : x
                ),
            ]
        );
    }

    private string NamedAsTheTable(
        InsertStatement insert,
        ConflictResolution conflict,
        string source,
        IReadOnlyList<string> values
    )
    {
        var columns = conflict.Columns.Select(x =>
        {
            var written = ColumnPosition(insert.Columns, x.Column);
            var sqlType = ColumnCast.Of(x.Stored)?.Sql ?? TypeName(x.Stored.Value.Name);

            var expr =
                written < 0 ? $"CAST(NULL AS {sqlType})" : $"CAST({values[written]} AS {sqlType})";

            return expr + " AS " + Quote(x.Column);
        });

        return $"(SELECT {string.Join(", ", columns)} FROM {source}) AS {Quote(insert.Table.Name)}";
    }

    private string CastToStoredType(
        string value,
        Dictionary<string, ColumnExpr> columnsByName,
        string columnName
    ) =>
        columnsByName.TryGetValue(columnName, out var col)
            ? $"CAST({value} AS {ColumnCast.Of(col.Stored)?.Sql ?? TypeName(col.Stored.Value.Name)})"
            : value;

    protected override (string Source, IReadOnlyList<string> Values, string Ordinal) ItemRows(
        IReadOnlyList<int> placeholders
    )
    {
        var lists = placeholders.Select(Placeholder);
        var values = placeholders.Select((_, i) => ItemName(i)).ToList();
        var names = string.Join(", ", placeholders.Select((_, i) => $"c{i}"));

        return (
            $"unnest({string.Join(", ", lists)}) WITH ORDINALITY AS __items({names}, n)",
            values,
            // Ordinality counts from one.
            ItemOrder + " - 1"
        );
    }

    protected override string RenderSelectKeptRows(SelectKeptRowsStatement kept)
    {
        var checkCol = "__t." + Quote(kept.Key[0].Column);

        var returned = kept.Returning.Select(
            (x, i) =>
            {
                var expr = RenderRead("__t." + Quote(x.Column), x) ?? ("__t." + Quote(x.Column));

                return i == 0
                    ? $"CASE WHEN {checkCol} IS NULL THEN {RenderMismatch(InsertRowFailureMarker.KeptRowMissingValue, expr)} ELSE {expr} END"
                    : expr;
            }
        );

        var keyValues = kept.Key.Select(
            (x, i) => $"{RenderKeptKeyValue(kept.KeyValues[i], x)} AS __k{i}"
        );

        var predicates = kept.Key.Select((x, i) => $"__t.{Quote(x.Column)} = __items.__k{i}");

        var sql = new StringBuilder();

        // A part of the key that is one value for the whole list, such as the tenant, is a column of the items as well:
        // compared by itself, it leaves the join, and a tenant that the statistics do not know yet is read once for each
        // item. OFFSET 0 keeps the subquery from being flattened, which would undo it.
        sql.Append("SELECT ")
            .Append(string.Join(", ", returned))
            .Append(" FROM (SELECT ")
            .Append(ItemOrder)
            .Append(", ")
            .Append(string.Join(", ", keyValues))
            .Append(" FROM ")
            .Append(InsertedItems(kept.Rows.Binds))
            .Append(" OFFSET 0) AS __items LEFT JOIN ")
            .Append(QualifyTable(kept.Table))
            .Append(" AS __t ON ")
            .Append(string.Join(" AND ", predicates));

        if (kept.OrderByItem)
        {
            sql.Append(" ORDER BY ").Append(ItemOrder);
        }

        return sql.ToString();
    }

    protected override string RenderKeptKeyValue(SqlValue value, ColumnExpr column)
    {
        var sqlType = ColumnCast.Of(column.Stored)?.Sql ?? TypeName(column.Stored.Value.Name);

        return $"CAST({RenderValue(value)} AS {sqlType})";
    }

    protected override string RenderInsert(InsertStatement insert)
    {
        if (
            insert.OrderByItem is not { } ordered
            || insert.Rows is not { } rows
            || insert.Returning is not { Count: > 0 } returning
        )
        {
            return base.RenderInsert(insert);
        }

        return ordered.GeneratedKey is { } generatedKey
            ? RenderOrderedByGeneratedKey(insert, rows, returning, generatedKey)
            : RenderOrderedByJoinKey(insert, rows, returning, ordered);
    }

    private string RenderOrderedByGeneratedKey(
        InsertStatement insert,
        InsertedRows rows,
        IReadOnlyList<ColumnExpr> returning,
        string generatedKey
    )
    {
        var (source, selectedValues) = InsertedRows(insert, rows);

        var sql = new StringBuilder();
        sql.Append("WITH __written AS (");
        AppendInsertHead(sql, insert);

        sql.Append(" SELECT ")
            .Append(string.Join(", ", selectedValues))
            .Append(" FROM ")
            .Append(source)
            .Append(" ORDER BY ")
            .Append(ItemOrder);

        if (insert.OnConflict is { } conflict)
        {
            AppendConflict(sql, insert.Table, conflict);
        }

        var returned = returning.Select(
            (x, i) => (RenderRead(Quote(x.Column), x) ?? Quote(x.Column)) + $" AS __r{i}"
        );

        sql.Append(" RETURNING ")
            .Append(string.Join(", ", returned))
            .Append(", ")
            .Append(Quote(generatedKey))
            .Append(" AS __ord) SELECT ")
            .Append(
                string.Join(
                    ", ",
                    Enumerable.Range(0, returning.Count).Select(i => $"__written.__r{i}")
                )
            )
            .Append(" FROM __written ORDER BY __written.__ord");

        return sql.ToString();
    }

    private string RenderOrderedByJoinKey(
        InsertStatement insert,
        InsertedRows rows,
        IReadOnlyList<ColumnExpr> returning,
        OrderedInsert ordered
    )
    {
        var joinKey = ordered.JoinKey.Concat(ordered.ToldApartBy).ToList();
        var values = ValuesOf(insert);
        var keyPositions = new Dictionary<int, int>();

        for (var i = 0; i < joinKey.Count; i++)
        {
            var position = ColumnPosition(insert.Columns, joinKey[i].Column);

            if (position < 0)
            {
                throw new InvalidOperationException(
                    $"Ordered insert join key column '{joinKey[i].Column}' is not among the inserted columns."
                );
            }

            keyPositions[position] = i;
        }

        var inputParts = new List<string> { ItemOrder };

        for (var i = 0; i < rows.Binds.Count; i++)
        {
            inputParts.Add(ItemName(i));
        }

        for (var i = 0; i < joinKey.Count; i++)
        {
            var column = joinKey[i];
            var position = ColumnPosition(insert.Columns, column.Column);
            var sqlType = ColumnCast.Of(column.Stored)?.Sql ?? TypeName(column.Stored.Value.Name);

            inputParts.Add($"CAST({values[position]} AS {sqlType}) AS __k{i}");
        }

        var selectedList = values
            .Select(
                (x, i) =>
                    keyPositions.TryGetValue(i, out var keyIndex) ? $"__items.__k{keyIndex}" : x
            )
            .ToList();

        if (insert.OnConflict is { Update.Condition: not null } && joinKey.Count > 0)
        {
            var firstKeyPos = ColumnPosition(insert.Columns, joinKey[0].Column);

            var keyRefs = Enumerable
                .Range(0, joinKey.Count)
                .Select(i => $"__items.__k{i}")
                .ToList();

            var notNulls = keyRefs.Select(k => $"{k} IS NOT NULL");
            var firstVal = selectedList[firstKeyPos];

            selectedList[firstKeyPos] =
                $"CASE WHEN count(*) OVER (PARTITION BY {string.Join(", ", keyRefs)}) > 1"
                + $" AND {string.Join(" AND ", notNulls)}"
                + $" THEN {RenderMismatch(KeyTwice, firstVal)} ELSE {firstVal} END";
        }

        var sql = new StringBuilder();

        sql.Append("WITH __input AS MATERIALIZED (SELECT ")
            .Append(string.Join(", ", inputParts))
            .Append(" FROM ")
            .Append(InsertedItems(rows.Binds))
            .Append("), __written AS (");

        AppendInsertHead(sql, insert);

        sql.Append(" SELECT ")
            .Append(string.Join(", ", selectedList))
            .Append(" FROM __input AS __items ORDER BY ")
            .Append(ItemOrder);

        if (insert.OnConflict is { } conflict)
        {
            AppendConflict(sql, insert.Table, conflict);
        }

        var returned = returning
            .Select((x, i) => (RenderRead(Quote(x.Column), x) ?? Quote(x.Column)) + $" AS __r{i}")
            .Concat(joinKey.Select((x, i) => $"{Quote(x.Column)} AS __k{i}"));

        var outerCols = Enumerable
            .Range(0, returning.Count)
            .Select(i =>
                i == 0
                    ? $"CASE WHEN {ItemOrder} IS NULL THEN {RenderMismatch(InsertRowFailureMarker.OrderedRowUnmatchedValue, "__written.__r0")} ELSE __written.__r0 END"
                    : $"__written.__r{i}"
            );

        var keyAliases = Enumerable.Range(0, joinKey.Count).Select(i => $"__k{i}").ToList();
        var keyList = string.Join(", ", keyAliases);

        // PostgreSQL has no hash for 'IS NOT DISTINCT FROM': the key, no part of which is missing, is compared with '=',
        // or every row would be compared with every item. What only tells the items apart may be missing.
        var joinPredicate = string.Join(
            " AND ",
            keyAliases.Select(
                (k, i) =>
                    i < ordered.JoinKey.Count
                        ? $"__written.{k} = __items.{k}"
                        : $"__written.{k} IS NOT DISTINCT FROM __items.{k}"
            )
        );

        sql.Append(" RETURNING ")
            .Append(string.Join(", ", returned))
            .Append(") SELECT ")
            .Append(string.Join(", ", outerCols))
            .Append(" FROM __written LEFT JOIN (SELECT ")
            .Append(keyList)
            .Append(", min(n) AS n FROM __input GROUP BY ")
            .Append(keyList)
            .Append(") AS __items ON ")
            .Append(joinPredicate)
            .Append(" ORDER BY ")
            .Append(ItemOrder);

        return sql.ToString();
    }

    private void AppendInsertHead(StringBuilder sql, InsertStatement insert)
    {
        sql.Append("INSERT INTO ").Append(QualifyTable(insert.Table));
        AppendAlias(sql, insert.OnConflict?.Update?.RowAlias);

        sql.Append(" (").Append(string.Join(", ", insert.Columns.Select(Quote))).Append(')');

        if (insert.OverridesGeneratedKey)
        {
            sql.Append(Overriding);
        }
    }

    private static int ColumnPosition(IReadOnlyList<string> columns, string column)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i] == column)
            {
                return i;
            }
        }

        return -1;
    }

    // The places a quotient of two Decimal values is rounded to (025 FR-007).
    private const string QuotientScale = "12";

    private const string MomentPattern = "'YYYY-MM-DD HH24:MI:SS.US'";

    private static readonly string ExactZero = "0." + new string('0', 60);

    // What C# trims (char.IsWhiteSpace); PostgreSQL trims spaces alone by itself.
    private const string WhiteSpace =
        @"E'\t\n\u000b\f\r \u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000'";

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

    public override bool LocksRows => true;

    // PostgreSQL asks for the right to create schemas before it looks whether the schema exists, which a role that
    // only uses `public` does not have.
    protected override string CreateSchema(string schema) =>
        schema == "public"
            ? "DO $goodb$ BEGIN IF to_regnamespace('public') IS NULL THEN CREATE SCHEMA \"public\"; END IF; END $goodb$"
            : base.CreateSchema(schema);

    protected override bool DeclaresForeignKeysInTable => false;

    public override DatabaseName Database => DatabaseName.PostgreSql;

    // 'serial' and 'BY DEFAULT' take the words too.
    protected override string Overriding => " OVERRIDING SYSTEM VALUE";

    protected override string RenderGenerated(ColumnDef column, ConstraintDef? key) =>
        (column.PrimaryKey ? " PRIMARY KEY" : string.Empty) + " GENERATED ALWAYS AS IDENTITY";

    // PostgreSQL picks a function by the types of its arguments. A parameter is bound with its type; anything else may be
    // of another type than the declared one, a column of a derived table included.
    protected override string RenderArgument(
        string sql,
        SqlExpr argument,
        FunctionParameter parameter
    )
    {
        if (parameter.ColumnType is not null)
        {
            return OfColumnType(sql, argument, parameter);
        }

        return IsParameter(argument)
            ? sql
            : "CAST(" + sql + " AS " + PostgreSqlColumnCasts.TypeOf(parameter) + ")";
    }

    private static bool IsParameter(SqlExpr argument) =>
        argument switch
        {
            GroupExpr group => IsParameter(group.Inner),
            _ => argument is ParamExpr,
        };

    public override string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"") + "\"";

    protected override string DeleteRuleClause(ForeignKeyDef foreignKey) =>
        foreignKey.DeleteRule == ForeignKeyDeleteRule.Null && foreignKey.SetNullColumns.Count > 0
            ? " ON DELETE SET NULL ("
                + string.Join(", ", foreignKey.SetNullColumns.Select(Quote))
                + ")"
            : base.DeleteRuleClause(foreignKey);

    protected override string RenderTableExists(TableExistsStatement exists)
    {
        var table = QualifyTable(exists.Table).Replace("'", "''");

        return "SELECT 1 WHERE to_regclass('" + table + "') IS NOT NULL";
    }

    // CREATE INDEX IF NOT EXISTS acquires a SHARE lock and checks table ownership even when the index already exists.
    // Check to_regclass first so EnsureCreated skips existing indexes without locking or requiring table ownership.
    protected override string RenderCreateIndex(CreateIndexStatement create)
    {
        var statement = base.RenderCreateIndex(create);

        if (!create.IfNotExists)
        {
            return statement;
        }

        var qualified = create.Table.Schema is { } schema
            ? Quote(schema) + "." + Quote(IndexName(create.Table, create.Index))
            : Quote(IndexName(create.Table, create.Index));

        var escaped = qualified.Replace("'", "''");
        var body = $" BEGIN IF to_regclass('{escaped}') IS NULL THEN {statement}; END IF; END ";

        return "DO " + DollarQuote(body);
    }

    // Without FORCE, so that the owner, who runs the migrations, sees every row; ForceRowSecurity adds FORCE (082).
    public string EnableRowSecurity(TableRef table) =>
        "ALTER TABLE " + QualifyTable(table) + " ENABLE ROW LEVEL SECURITY";

    /// <summary>Holds the owner of the table to its row level security policies too (082).</summary>
    public string ForceRowSecurity(TableRef table) =>
        "ALTER TABLE " + QualifyTable(table) + " FORCE ROW LEVEL SECURITY";

    /// <summary>Lifts <c>FORCE ROW LEVEL SECURITY</c> so the owner sees every row again (082).</summary>
    public string UnforceRowSecurity(TableRef table) =>
        "ALTER TABLE " + QualifyTable(table) + " NO FORCE ROW LEVEL SECURITY";

    public string CreatePolicy(TableRef table, PolicyDef policy)
    {
        var condition = CheckSqlWriter.Write(policy.Condition, PostgreSqlCheckSql.Instance);

        var roles = policy.IsOfRoles
            ? " TO " + string.Join(", ", policy.Roles.Select(x => Quote(x.Value)))
            : "";

        var command = policy.Command is { } one
            ? " FOR " + PolicyCommandWords.WordOf(one).ToUpperInvariant()
            : "";

        // PostgreSQL takes no row to read for an 'insert', and no row to write for the two that write none (069).
        var reads = policy.Command == PolicyCommand.Insert ? "" : " USING (" + condition + ")";

        var writes = policy.Command is PolicyCommand.Select or PolicyCommand.Delete
            ? ""
            : " WITH CHECK (" + condition + ")";

        return "CREATE POLICY " + PolicyTarget(table, policy) + command + roles + reads + writes;
    }

    /// <summary>The statement that writes <see cref="PolicyComment"/> on a policy that was created.</summary>
    public string CommentOnPolicy(TableRef table, PolicyDef policy) =>
        "COMMENT ON POLICY "
        + PolicyTarget(table, policy)
        + " IS '"
        + PolicyComment(policy).Replace("'", "''")
        + "'";

    /// <summary>
    /// What Goodb writes on a policy of its own, by which the policy of the database is known to be the one of the
    /// schema. The parts of the condition are in one order, whatever the order in which they were declared.
    /// </summary>
    public static string PolicyComment(PolicyDef policy)
    {
        var parts = Conjuncts(policy.Condition)
            .Select(x => CheckSqlWriter.Write(x, PostgreSqlCheckSql.Instance))
            .OrderBy(x => x, StringComparer.Ordinal);

        return "goodb: " + string.Join(" AND ", parts);
    }

    protected override string RenderAddPolicy(AddPolicyStatement add) =>
        EnableRowSecurity(add.Table)
        + (add.Policies.Any(x => x.IsForced) ? "; " + ForceRowSecurity(add.Table) : "")
        + string.Concat(
            add.Policies.Select(x =>
                "; " + CreatePolicy(add.Table, x) + "; " + CommentOnPolicy(add.Table, x)
            )
        );

    // PostgreSQL has a native regex match operator, so a `regex` constraint becomes a CHECK.
    protected override string RenderPattern(string column, PatternCondition pattern) =>
        PostgreSqlColumnCasts.ReadAsText(Quote(column), pattern.ColumnType)
        + " ~ '"
        + pattern.Pattern.Replace("'", "''")
        + "'";

    protected override ICheckSqlDialect CheckDialect(SqlExpr? expression) =>
        PostgreSqlCheckSql.Instance;

    // PostgreSQL has no expression that raises an error. A text that is no boolean fails and is quoted by the error,
    // and concat is not immutable, so the planner does not convert it before the branch is reached.
    protected override string RenderMismatch(string failure, string value) =>
        "CASE WHEN CAST(concat('" + failure + "') AS boolean) THEN " + value + " END";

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
            _ when ValueCollectionType.Of(dslType) is not null => "::"
                + TypeName(GoodbType.From(dslType)),
            _ => string.Empty,
        };

    // The value is stored as the JSON of a collection writes it, so its text is read back as its type. A moment has no
    // offset in that text, and is in UTC.
    protected override string RenderMapItem(MapItemExpr item, string map, string key)
    {
        var value = ValueCollectionType.Of(item.Type.Name)!.Element;
        var stored = "(" + map + " ->> CAST(" + key + " AS text))";

        return value switch
        {
            "String" => stored,
            "DateTime" => "(CAST(" + stored + " AS timestamp) AT TIME ZONE 'UTC')",
            _ => "CAST(" + stored + " AS " + TypeName(value) + ")",
        };
    }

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

        return $"(SELECT {extracted} FROM (SELECT {path} AS \"__v\") AS \"__json\")";
    }

    // As the JSON of a collection writes a key of the type, which the keys of the column are.
    protected override string RenderKeyText(string value, GoodbType type) =>
        type.Name switch
        {
            "Uuid" => "upper(CAST(" + value + " AS text))",
            "DateTime" => "to_char(" + value + " AT TIME ZONE 'UTC', " + MomentPattern + ")",
            "LocalDateTime" => "to_char(" + value + ", " + MomentPattern + ")",
            "Date" => "to_char(" + value + ", 'YYYY-MM-DD')",
            // Seven digits of a second where there is a fraction of it, and none where there is not.
            "Time" => "regexp_replace(to_char(DATE '2000-01-01' + "
                + value
                + ", 'HH24:MI:SS.US') || '0', '\\.0+$', '')",
            "Bool" => "CAST(CAST(" + value + " AS integer) AS text)",
            _ => "CAST(" + value + " AS text)",
        };

    // '@>' and '?' are what a GIN index of the column serves.
    protected override string RenderCollectionQuestion(
        CollectionQuestionExpr question,
        string column,
        string sought
    )
    {
        var collection = ValueCollectionType.Of(question.Type.Name)!;

        return question.Question switch
        {
            CollectionQuestion.Contains => "("
                + column
                + " @> ARRAY[CAST("
                + sought
                + " AS "
                + TypeName(GoodbType.From(collection.Element))
                + ")])",
            CollectionQuestion.ContainsKey => "(" + column + " ? CAST(" + sought + " AS text))",
            _ when collection.IsMap => "CASE WHEN "
                + column
                + " IS NOT NULL THEN CAST((SELECT count(*) FROM jsonb_object_keys("
                + column
                + ")) AS integer) END",
            _ => "cardinality(" + column + ")",
        };
    }

    // Each is one expression over the stored column, which an update that waited for another computes again from the
    // row that the other left, so neither loses the items of the other.
    protected override string RenderCollectionChange(
        CollectionChangeExpr change,
        string column,
        string operand,
        string value
    ) =>
        change.Operation switch
        {
            CollectionOperation.Union => column
                + " || "
                + Unnested(operand, "NOT (\"__e\" = ANY(" + column + "))"),
            CollectionOperation.Concat => column + " || " + operand,
            CollectionOperation.Except => Unnested(column, "NOT (\"__e\" = ANY(" + operand + "))"),
            CollectionOperation.Put => column
                + " || jsonb_build_object("
                + operand
                + "::text, "
                + value
                + "::jsonb)",
            _ => column + " - " + operand + "::text",
        };

    // The items of an array that meet the condition, in their order.
    private static string Unnested(string array, string condition) =>
        "ARRAY(SELECT \"__e\" FROM unnest("
        + array
        + ") WITH ORDINALITY AS \"__u\"(\"__e\", \"__n\") WHERE "
        + condition
        + " ORDER BY \"__n\")";

    // A timestamptz is written in the time zone of the session, so the instants are first made the time of UTC.
    protected override string RenderCollectionText(string sql, GoodbType type) =>
        ValueCollectionType.Of(type.Name) is { IsMap: false, Element: "DateTime" }
            ? "to_jsonb(CASE WHEN "
                + sql
                + " IS NOT NULL THEN ARRAY(SELECT \"e\" AT TIME ZONE 'UTC' FROM unnest("
                + sql
                + ") WITH ORDINALITY AS \"u\"(\"e\", \"n\") ORDER BY \"n\") END)"
            : "to_jsonb(" + sql + ")";

    // PostgreSQL would compute two smallint as one and a real with an integer in double precision, so the operands
    // are first made of the type C# gives the result.
    protected override string RenderCast(string sql, GoodbType from, GoodbType to) =>
        "CAST(" + sql + " AS " + TypeName(to) + ")";

    // PostgreSQL compares a whole number with a numeric exactly and converts a bigint to double precision as C# does,
    // but it compares an integer with a real in double precision.
    protected override string RenderComparedWhole(string sql, ComparedWholeExpr whole) =>
        whole.To.Name == "Float" || (whole.IsComputed && whole.To == GoodbType.Decimal)
            ? RenderCast(sql, whole.From, whole.To)
            : sql;

    // PostgreSQL chooses the scale of a quotient by the size of its operands. A dividend with more places than any
    // pair of decimals needs makes it exact enough to be rounded once to the places of the language.
    protected override string RenderArithmetic(
        ArithmeticExpr arithmetic,
        string left,
        string right
    ) =>
        arithmetic is { Operator: ArithmeticOperator.Divide }
        && arithmetic.Type == GoodbType.Decimal
            ? "round((" + left + " + " + ExactZero + ") / " + right + ", " + QuotientScale + ")"
            : base.RenderArithmetic(arithmetic, left, right);

    // The driver cannot read a numeric with more digits than a decimal holds, and numeric keeps every one. The
    // subqueries name the value and the places it can keep, so the expression is written once.
    protected override string RenderFit(string sql) =>
        "(SELECT CASE WHEN scale(\"v\") > \"s\" THEN round(\"v\", \"s\") ELSE \"v\" END FROM (SELECT \"v\", "
        + "CASE WHEN abs(\"v\") < 1 THEN 28 ELSE greatest(0, 28 - length(trunc(abs(\"v\"))::text)) END AS \"s\" "
        + "FROM (SELECT "
        + sql
        + " AS \"v\") AS \"__value\") AS \"__fit\")";

    // A Byte is a smallint. Moved to be around zero and multiplied by 256, only a number from 0 to 255 is still a
    // smallint; the others raise "smallint out of range".
    protected override string RenderByteRange(string sql) =>
        "CAST((" + sql + " - 128) * 256 AS smallint) / 256 + 128";

    protected override string RenderTextFunction(
        TextFunction function,
        string text,
        string argument
    ) =>
        function switch
        {
            TextFunction.Contains => "(strpos(" + text + ", " + argument + ") > 0)",
            TextFunction.StartsWith => "starts_with(" + text + ", " + argument + ")",
            // A suffix is a prefix of the text read backwards. 'right' would write the argument twice, which doubles
            // the statement with every level it is nested in.
            TextFunction.EndsWith => "starts_with(reverse("
                + text
                + "), reverse("
                + argument
                + "))",
            TextFunction.ByteLength => "octet_length(" + text + ")",
            TextFunction.ToLower => "lower(" + text + ")",
            TextFunction.ToUpper => "upper(" + text + ")",
            TextFunction.Trim => "btrim(" + text + ", " + WhiteSpace + ")",
            _ => "length(" + text + ")",
        };

    // LIKE is case-sensitive and takes '\' as its escape.
    protected override string RenderLike(string text, LikePattern pattern) =>
        text + " LIKE " + TextLiteral(string.Concat(pattern.Pieces.Select(Like)));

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
        var bound = cast.Length == 0 ? placeholder : placeholder + cast + "[]";

        // The values of the list are converted as a single one would be.
        var list =
            type.Name == "Float" && elementType.NeedsConversionToCompareAs(type)
                ? "CAST(" + bound + " AS " + TypeName(type) + "[])"
                : bound;

        return operand + (negated ? " <> ALL(" : " = ANY(") + list + ")";
    }

    // One typed array per column, taken from a lateral subquery that carries the collection's alias.
    protected override IReadOnlyList<string> RenderCollection(
        CollectionItem collection,
        bool numbered
    ) => [.. collection.Columns.Select((_, i) => Quote(collection.Alias) + "." + ElementName(i))];

    // 'OF' is always written, so that the rows that joins read beside are not locked (059).
    protected override string RenderRowLock(SqlRowLock rowLock) =>
        rowLock.Strength switch
        {
            RowLockStrength.Update => " FOR UPDATE",
            RowLockStrength.NoKeyUpdate => " FOR NO KEY UPDATE",
            RowLockStrength.Share => " FOR SHARE",
            _ => " FOR KEY SHARE",
        }
        + " OF "
        + string.Join(", ", rowLock.Aliases.Select(Quote))
        + rowLock.Wait switch
        {
            RowLockWait.SkipLocked => " SKIP LOCKED",
            RowLockWait.NoWait => " NOWAIT",
            _ => string.Empty,
        };

    protected override bool NeedsSingleRowFrom(SelectBlock block) =>
        block.Joins.Count > 0 || block.Items.OfType<CollectionItem>().Any();

    // PostgreSQL evaluates a lateral subquery before LIMIT, so a paged statement chooses its page in a derived
    // table first (016 FR-021).
    protected override void AppendCollections(
        StringBuilder sb,
        IReadOnlyList<SqlSelectItem> items,
        bool numbered
    )
    {
        foreach (var collection in items.OfType<CollectionItem>())
        {
            var elements = ElementRows(collection);

            // The same terms in every aggregate keep the arrays aligned.
            var order = elements is { } rows
                ? OrderByClause(rows.Order, numbered)
                : OrderByClause(collection.Rows.OrderBy, numbered);

            var arrays = collection.Columns.Select(
                (x, i) =>
                    "array_agg("
                    + Element(elements is null ? RenderExpr(x, numbered) : Quote(ElementName(i)), x)
                    + order
                    + ") AS "
                    + ElementName(i)
            );

            sb.Append(" CROSS JOIN LATERAL (SELECT ").Append(string.Join(", ", arrays));

            if (elements is { } derived)
            {
                sb.Append(" FROM (")
                    .Append(RenderBlock(derived.Rows, numbered))
                    .Append(") \"__rows\"");
            }
            else
            {
                AppendSource(sb, collection.Rows, numbered);
                sb.Append(RenderWhere(collection.Rows.Where, numbered));
            }

            sb.Append(") ").Append(Quote(collection.Alias));
        }
    }

    private string Element(string sql, SqlExpr column) => RenderRead(sql, column) ?? sql;

    // OFFSET 0 keeps the subquery from being flattened, which would compute the value once for each use.
    protected override string RenderCompute(ComputeJoin compute, string value) =>
        " CROSS JOIN LATERAL (SELECT "
        + value
        + " AS "
        + Quote(compute.Name)
        + " OFFSET 0) "
        + Quote(compute.Alias);

    // A sum and a count are wider here than in C#, so they are made its type, which fails where C# overflows.
    protected override string RenderAggregate(AggregateExpr aggregate, string value) =>
        aggregate.Function switch
        {
            AggregateFunction.Count => "CAST(count(*) AS integer)",
            AggregateFunction.Min => "min(" + value + ")",
            AggregateFunction.Max => "max(" + value + ")",
            AggregateFunction.Sum => Sum(aggregate, value),
            _ => Average(aggregate, value),
        };

    // C# adds up single precision in double precision.
    private string Sum(AggregateExpr aggregate, string value)
    {
        var sum = "COALESCE(sum(" + Widened(aggregate.ValueType, value) + "), 0)";

        return aggregate.Type.Name is "Int" or "Long" or "Float"
            ? "CAST(" + sum + " AS " + TypeName(aggregate.Type) + ")"
            : sum;
    }

    // The sum over the count, both NULL-skipping, which is NULL for no value: nothing is divided by zero.
    private static string Average(AggregateExpr aggregate, string value)
    {
        var count = "count(" + value + ")";

        if (aggregate.Type == GoodbType.Decimal)
        {
            return "round((sum("
                + value
                + ") + "
                + ExactZero
                + ") / "
                + count
                + ", "
                + QuotientScale
                + ")";
        }

        var average =
            "CAST(sum(" + Widened(aggregate.ValueType, value) + ") AS double precision) / " + count;

        return aggregate.Type.Name == "Float" ? "CAST(" + average + " AS real)" : average;
    }

    private static string Widened(GoodbType type, string value) =>
        type.Name == "Float" ? "CAST(" + value + " AS double precision)" : value;

    protected override string NativeFunc(string func) =>
        func switch
        {
            "now" => "now()",
            _ => func + "()",
        };

    // GoodbQL value type → PostgreSQL column type (FR-020). Falls back to text.
    private static readonly Dictionary<string, string> SqlMap = new(System.StringComparer.Ordinal)
    {
        ["String"] = "text",
        ["Char"] = "text",
        ["Byte"] = "smallint",
        ["Bytes"] = "bytea",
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

    public override string TypeName(string dslType)
    {
        if (ValueCollectionType.Of(dslType) is { } collection)
        {
            return collection.IsMap ? "jsonb" : TypeName(collection.Element) + "[]";
        }

        return SqlMap.TryGetValue(dslType, out var sql) ? sql : "text";
    }

    protected override string RenderFilled(string literal) =>
        literal == ColumnDefaults.EmptyArray ? "'{}'" : literal;

    private static string Like(LikePiece piece) =>
        piece.Kind switch
        {
            LikePieceKind.AnyRun => "%",
            LikePieceKind.AnyCharacter => "_",
            _ => piece.Character is '%' or '_' or '\\'
                ? "\\" + piece.Character
                : piece.Character.ToString(),
        };

    private string PolicyTarget(TableRef table, PolicyDef policy) =>
        Quote(policy.Name) + " ON " + QualifyTable(table);

    private static IEnumerable<SqlExpr> Conjuncts(SqlExpr condition) =>
        condition is LogicalExpr { Operator: LogicalOperator.And } both
            ? Conjuncts(both.Left).Concat(Conjuncts(both.Right))
            : [condition];

    private static string DollarQuote(string body)
    {
        var tag = "$goodb$";
        var suffix = 0;

        while (body.Contains(tag))
        {
            tag = $"$goodb{suffix++}$";
        }

        return tag + body + tag;
    }

    private static string JsonIntegerExtraction(string min, string max, string sqlType) =>
        "CASE WHEN jsonb_typeof(\"__v\") = 'number' THEN "
        + $"(SELECT CASE WHEN \"__n\" = trunc(\"__n\") AND \"__n\" >= {min} AND \"__n\" <= {max} "
        + $"THEN CAST(\"__n\" AS {sqlType}) END "
        + "FROM (SELECT CAST(\"__v\" AS numeric) AS \"__n\") AS \"__num\") END";

    private static string JsonRealExtraction(
        string minSubnormalHalf,
        string maxOverflowHalf,
        string sqlType
    ) =>
        "CASE WHEN jsonb_typeof(\"__v\") = 'number' THEN "
        + $"(SELECT CASE WHEN \"__n\" = 0 THEN CAST(0 AS {sqlType}) "
        + $"WHEN abs(\"__n\") > CAST('{minSubnormalHalf}' AS numeric) "
        + $"AND abs(\"__n\") < CAST('{maxOverflowHalf}' AS numeric) "
        + $"THEN CAST(\"__n\" AS {sqlType}) END "
        + "FROM (SELECT CAST(\"__v\" AS numeric) AS \"__n\") AS \"__num\") END";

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
