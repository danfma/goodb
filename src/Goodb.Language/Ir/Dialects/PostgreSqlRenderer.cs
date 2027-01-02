using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.Abstractions.Mapping;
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
    protected override (string Source, IReadOnlyList<string> Values) InsertedRows(
        InsertStatement insert,
        InsertedRows rows
    )
    {
        var (baseSource, baseValues) = base.InsertedRows(insert, rows);

        // 083 FR-023 & #26: when 'else update' has an 'if' condition (so PostgreSQL would not raise 21000 for refused
        // items) or calls a database function (which may itself raise 21000), detect duplicate conflict keys explicitly
        // and carry the second item's zero-based position in the marker.
        if (!ListUpsertDuplicates.NeedsMarkerOnPostgreSql(insert))
        {
            return (baseSource, baseValues);
        }

        var conflict = insert.OnConflict!;
        var key = conflict.Key.Select(x => ColumnPosition(insert.Columns, x)).ToList();
        var columnsByName = conflict.Columns.ToDictionary(x => x.Column, StringComparer.Ordinal);

        var isInIndex = conflict.Condition is { } condition
            ? "(" + IndexCondition(condition) + ") IS TRUE"
            : null;

        var (source, values, ordinal) = RowsForDuplicateCheck(
            insert,
            conflict,
            baseSource,
            baseValues,
            isInIndex
        );

        var parts = key.Select(index =>
                isInIndex is not null
                    ? values[index]
                    : CastToStoredType(values[index], columnsByName, insert.Columns[index])
            )
            .ToList();

        var counted = isInIndex is null ? parts : [.. parts, isInIndex];

        var conflicts = ListUpsertDuplicates
            .PresenceOf(conflict, parts.Select((x, i) => (conflict.Key[i], x)))
            .Concat(isInIndex is null ? [] : [isInIndex])
            .Prepend(
                $"row_number() OVER (PARTITION BY {string.Join(", ", counted)} ORDER BY {ordinal}) = 2"
            );

        var first = key[0];
        var prefix = ListUpsertDuplicates.PrefixOf(insert, conflict);
        var position = ordinal + " - 1";

        return (
            source,
            [
                .. values.Select(
                    (x, i) =>
                        i == first
                            ? "CASE WHEN "
                                + string.Join(" AND ", conflicts)
                                + $" THEN {RenderDuplicateMismatch(prefix, position, x)} ELSE {x} END"
                            : x
                ),
            ]
        );
    }

    private (string Source, IReadOnlyList<string> Values, string Ordinal) RowsForDuplicateCheck(
        InsertStatement insert,
        ConflictResolution conflict,
        string source,
        IReadOnlyList<string> values,
        string? isInIndex
    )
    {
        if (isInIndex is null)
        {
            return (source, values, ItemOrder);
        }

        var ordinal = ListUpsertDuplicates.UniqueOrdinalAlias(conflict.Columns);

        return (
            NamedAsTheTable(insert, conflict, source, values, ordinal),
            [.. insert.Columns.Select(Quote)],
            ordinal
        );
    }

    private string NamedAsTheTable(
        InsertStatement insert,
        ConflictResolution conflict,
        string source,
        IReadOnlyList<string> values,
        string ordinal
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

        return $"(SELECT {string.Join(", ", columns)}, {ItemOrder} AS {ordinal} FROM {source}) AS {Quote(insert.Table.Name)}";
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
        // A row that is there may have no value in a column whose nulls are the same, so it is told by one of its own.
        var found = ListUpsertDuplicates.UniqueOrdinalAlias(kept.Returning);

        var checkCol =
            kept.SameNulls.Count == 0 ? "__t." + Quote(kept.Key[0].Column) : "__t." + found;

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

        var predicates = string.Join(
            " AND ",
            kept.Key.Select(
                (x, i) => KeptKeyIs(kept, x, "__t." + Quote(x.Column), $"__items.__k{i}")
            )
        );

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
            .Append(
                kept.SameNulls.Count == 0
                    ? $"{QualifyTable(kept.Table)} AS __t ON {predicates}"
                    : RowOfTheItem(kept, found, predicates)
            );

        if (kept.OrderByItem)
        {
            sql.Append(" ORDER BY ").Append(ItemOrder);
        }

        return sql.ToString();
    }

    // No join is made by a condition with OR, for which PostgreSQL reads the whole table. Here it is asked once for each
    // item, and answered by the index; OFFSET 0 keeps it from being made a join again.
    private string RowOfTheItem(SelectKeptRowsStatement kept, string found, string predicates)
    {
        var columns = kept.Returning.Select(x => ", __t." + Quote(x.Column)).Distinct();

        return $"LATERAL (SELECT true AS {found}{string.Concat(columns)} FROM {QualifyTable(kept.Table)} AS __t"
            + $" WHERE {predicates} OFFSET 0) AS __t ON true";
    }

    // One of the two is a search of the index, whether the value is missing or not; 'IS NOT DISTINCT FROM' is none.
    protected override string RenderSameKeyValue(string column, string value, GoodbType type) =>
        $"({column} = {value} OR ({column} IS NULL AND {value} IS NULL))";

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

        if (ListUpsertDuplicates.NeedsMarkerOnPostgreSql(insert) && joinKey.Count > 0)
        {
            var firstKeyPos = ColumnPosition(insert.Columns, joinKey[0].Column);

            var keyRefs = Enumerable
                .Range(0, joinKey.Count)
                .Select(i => $"__items.__k{i}")
                .ToList();

            var conflicts = ListUpsertDuplicates
                .PresenceOf(insert.OnConflict!, keyRefs.Select((x, i) => (joinKey[i].Column, x)))
                .Prepend(
                    $"row_number() OVER (PARTITION BY {string.Join(", ", keyRefs)} ORDER BY {ItemOrder}) = 2"
                );

            var firstVal = selectedList[firstKeyPos];
            var prefix = ListUpsertDuplicates.PrefixOf(insert, insert.OnConflict!);

            selectedList[firstKeyPos] =
                "CASE WHEN "
                + string.Join(" AND ", conflicts)
                + $" THEN {RenderDuplicateMismatch(prefix, ItemOrder + " - 1", firstVal)} ELSE {firstVal} END";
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
        // or every row would be compared with every item. What only tells the items apart may be missing. A part of the
        // key whose nulls are the same (101) is compared as an array, where two nulls are equal, and which has a hash.
        var joinPredicate = string.Join(
            " AND ",
            keyAliases.Select(
                (k, i) =>
                    i < ordered.JoinKey.Count
                        ? insert.OnConflict is { } target && target.HasSameNulls(joinKey[i].Column)
                            ? $"ARRAY[__written.{k}] = ARRAY[__items.{k}]"
                            : $"__written.{k} = __items.{k}"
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

    // Without it a view reads as the role that owns it, and the policies of what it reads hold for nobody (099).
    protected override string ViewOptions => " WITH (security_invoker = true)";

    /// <summary>
    /// Puts a view in the place of one that has its first columns, which keeps its owner, its privileges, its comments and
    /// what reads it, and not its options.
    /// </summary>
    public string ReplaceView(
        TableRef view,
        IReadOnlyList<string> columns,
        SqlStatement query,
        IReadOnlyList<SqlBind> binds
    ) => $"CREATE OR REPLACE VIEW {PlainView(view, columns, query, binds)}";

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
            _ => argument is ParamExpr or WrittenValueExpr,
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

    protected override string SameNullsClause => " NULLS NOT DISTINCT";

    protected override IEnumerable<string> PeriodElements(IndexDef index) =>
        index.Period is { } period ? [PeriodDefinition(index, period)] : [];

    // What the periods are compared for stands first, so that a filter by it alone reads the index well.
    private string PeriodDefinition(IndexDef index, PeriodDef period)
    {
        var equalities = index
            .Columns.Select(x => x.Column!)
            .Where(x => x != period.Start && x != period.End)
            .Select(x => Quote(x) + " WITH =");

        // SQL comes in the parentheses that the clause asks for.
        var condition = index.Condition switch
        {
            null => string.Empty,
            SqlCondition x => " WHERE " + IndexCondition(x),
            { } x => " WHERE (" + IndexCondition(x) + ")",
        };

        return $"CONSTRAINT {Quote(index.Name)} EXCLUDE USING gist ("
            + string.Join(", ", equalities.Append(PeriodRange(period) + " WITH &&"))
            + ")"
            + condition;
    }

    /// <summary>The range of a period of a row: with its start, and without its end unless the period includes it.</summary>
    /// <param name="period">The period.</param>
    /// <param name="row">The name of the row where a statement reads several, or null.</param>
    public string PeriodRange(PeriodDef period, string? row = null)
    {
        var qualifier = row is null ? string.Empty : row + ".";
        var bounds = period.IncludesEnd ? ", '[]'" : string.Empty;

        return $"{period.Range.Name}({qualifier}{Quote(period.Start)}, {qualifier}{Quote(period.End)}{bounds})";
    }

    // CREATE INDEX IF NOT EXISTS acquires a SHARE lock and checks table ownership even when the index already exists.
    // Check to_regclass first so EnsureCreated skips existing indexes without locking or requiring table ownership.
    protected override string RenderCreateIndex(CreateIndexStatement create)
    {
        if (create.Index.Period is { } period)
        {
            return "ALTER TABLE "
                + QualifyTable(create.Table)
                + " ADD "
                + PeriodDefinition(create.Index, period);
        }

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
            .Select(x => CheckSqlWriter.Write(x, PostgreSqlPolicyMark.Instance))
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

    protected override string WrittenLiteral(SqlBind bind) => PostgreSqlWrittenLiteral.Of(bind);

    public override bool KeepsRowsOfViews => true;

    public override string RefuseRowSecurityUnder(KeptRows view) =>
        "DO " + DollarQuote(RowSecurityUnderView.RefusalBefore(view));

    public override string RefuseRowSecurityUnderAny(
        IReadOnlyList<KeptRows> views,
        RowSecurityAsked asked
    ) => "DO " + DollarQuote(RowSecurityUnderView.RefusalUnder(views, asked));

    public override string ViewExists(TableRef view, bool isMaterialized) =>
        $"SELECT 1 FROM pg_catalog.pg_class WHERE oid = to_regclass('{QualifyTable(view).Replace("'", "''")}') AND relkind = '{(isMaterialized ? 'm' : 'v')}'";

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
            _ when collection.IsMap => ReadOnce(question.Column, column, CountedKeys),
            _ => "cardinality(" + column + ")",
        };
    }

    private static string CountedKeys(string map) =>
        "CASE WHEN "
        + map
        + " IS NOT NULL THEN CAST((SELECT count(*) FROM jsonb_object_keys("
        + map
        + ")) AS integer) END";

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
    protected override string RenderCollectionText(CollectionTextExpr collection, string sql) =>
        "to_jsonb("
        + (
            ValueCollectionType.Of(collection.Type.Name) is { IsMap: false, Element: "DateTime" }
                ? ReadOnce(collection.Operand, sql, InstantsInUtc)
                : sql
        )
        + ")";

    private static string InstantsInUtc(string instants) =>
        "CASE WHEN "
        + instants
        + " IS NOT NULL THEN ARRAY(SELECT \"e\" AT TIME ZONE 'UTC' FROM unnest("
        + instants
        + ") WITH ORDINALITY AS \"u\"(\"e\", \"n\") ORDER BY \"n\") END";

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

    protected override string RenderDays(ArithmeticExpr arithmetic, string left, string right) =>
        RenderArithmetic(
            arithmetic,
            OfKnownType(left, Ungrouped(arithmetic.Left), "date"),
            OfKnownType(
                right,
                Ungrouped(arithmetic.Right),
                arithmetic.Type == GoodbType.Int ? "date" : "integer"
            )
        );

    protected override string RenderMoved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    )
    {
        var number = Ungrouped(arithmetic.Right);

        return PostgreSqlDuration.Moved(
            arithmetic,
            unit,
            OfKnownType(instant, Ungrouped(arithmetic.Left), TypeName(arithmetic.Type.Name)),
            number is ParamExpr ? count : OfKnownType(count, number, "integer")
        );
    }

    private static SqlExpr Ungrouped(SqlExpr expression) =>
        expression is GroupExpr group ? Ungrouped(group.Inner) : expression;

    // PostgreSQL wraps FitExpr, JsonValueExpr, Map count, DateTime array-text conversion and a zone that runs again inside
    // nested subqueries, so group aggregates inside them must be hoisted to the grouped block first (087).
    protected override bool WrapsAggregateInSubquery(SqlExpr node) =>
        node switch
        {
            FitExpr or JsonValueExpr or TextCastExpr { ReadsText: true } => true,
            InZoneExpr z => !z.IsZoneJudged && SqlInspect.RunsAgain(z.Zone),
            InstantOfPlaceExpr i => !i.IsZoneJudged && SqlInspect.RunsAgain(i.Zone),
            CollectionQuestionExpr q => q.Question == CollectionQuestion.Count
                && ValueCollectionType.Of(q.Type.Name)?.IsMap == true,
            CollectionTextExpr c => ValueCollectionType.Of(c.Type.Name)
                is { IsMap: false, Element: "DateTime" },
            _ => false,
        };

    // The driver cannot read a numeric with more digits than a decimal holds, and numeric keeps every one. The
    // subqueries name the value and the places it can keep, so the expression is written once.
    protected override string RenderFit(FitExpr fit, string operand) =>
        "(SELECT CASE WHEN scale(\"v\") > \"s\" THEN round(\"v\", \"s\") ELSE \"v\" END FROM (SELECT \"v\", "
        + "CASE WHEN abs(\"v\") < 1 THEN 28 ELSE greatest(0, 28 - length(trunc(abs(\"v\"))::text)) END AS \"s\" "
        + "FROM "
        + Named(fit.Operand, operand, "\"v\"")
        + " AS \"__value\") AS \"__fit\")";

    // A value that is read more than once, under a name. PostgreSQL pulls such a subquery up and copies the value to each
    // place that reads the name, so a query or a call in it would run for each of them (#369, #384). OFFSET 0 keeps the
    // subquery as it is.
    private static string Named(SqlExpr value, string sql, string name) =>
        "(SELECT " + sql + " AS " + name + (SqlInspect.RunsAgain(value) ? " OFFSET 0)" : ")");

    // What 'write' makes of a value that it writes more than once: of its name where the value runs again, so that it runs
    // once (#369), and of the value itself elsewhere.
    private static string ReadOnce(SqlExpr value, string sql, System.Func<string, string> write) =>
        SqlInspect.RunsAgain(value)
            ? "(SELECT "
                + write("\"__r\"")
                + " FROM "
                + Named(value, sql, "\"__r\"")
                + " AS \"__once\")"
            : write(sql);

    // A Byte is a smallint. Moved to be around zero and multiplied by 256, only a number from 0 to 255 is still a
    // smallint; the others raise "smallint out of range".
    protected override string RenderByteRange(string sql) =>
        "CAST((" + sql + " - 128) * 256 AS smallint) / 256 + 128";

    protected override string RenderTextFunction(
        TextFunction function,
        string text,
        string argument
    ) => TextCall(function, text, argument);

    protected override string RenderMomentPart(string moment, MomentPart part) =>
        part switch
        {
            MomentPart.Date => "CAST(" + moment + " AS date)",
            MomentPart.Time => "CAST(" + moment + " AS time)",
            MomentPart.Year => Extracted("year", moment),
            MomentPart.Month => Extracted("month", moment),
            MomentPart.Day => Extracted("day", moment),
            _ => Extracted("hour", moment),
        };

    // 'extract' gives a numeric.
    private static string Extracted(string field, string moment) =>
        "CAST(extract(" + field + " FROM " + moment + ") AS integer)";

    protected override string RenderInZone(InZoneExpr inZone, string instant, string zone) =>
        "("
        + Whole(instant, inZone.Instant)
        + " AT TIME ZONE "
        + (inZone.IsZoneJudged ? zone : ReadOnce(inZone.Zone, zone, NameOrRefused))
        + ")";

    // 'AT TIME ZONE' binds before the '+' of an instant that is moved (126), which comes without parentheses from a 'let'.
    private static string Whole(string sql, SqlExpr instant) =>
        instant is ArithmeticExpr ? "(" + sql + ")" : sql;

    // PostgreSQL takes the later of the two instants where the clocks skip the time or show it twice, and keeps 'infinity'.
    protected override string RenderInstantOfPlace(
        InstantOfPlaceExpr instant,
        string day,
        string time,
        string zone
    ) =>
        "(("
        + OfKnownType(day, instant.Day, "date")
        + " + "
        + OfKnownType(time, instant.Time, "time")
        + ") AT TIME ZONE "
        + (instant.IsZoneJudged ? zone : ReadOnce(instant.Zone, zone, NameOrRefused))
        + ")";

    // PostgreSQL picks '+' by the types of its sides, and a parameter, or what is computed of some, may have none.
    private static string OfKnownType(string sql, SqlExpr value, string type) =>
        value
            is ColumnExpr
                or DateExpr
                or TimeExpr
                or MomentPartExpr
                or WrittenValueExpr
                or NowExpr
                or InZoneExpr
                or InstantOfPlaceExpr
                or ArithmeticExpr { IsOfDays: true }
                or ArithmeticExpr { Unit: not null }
            ? sql
            : "CAST(" + sql + " AS " + type + ")";

    // A date and a whole number of days are a date, and 'infinity' stays what it is.
    protected override string RenderUtcMidnight(string day, int days)
    {
        var counted = days switch
        {
            0 => day,
            < 0 => day + " - " + (-days).ToString(CultureInfo.InvariantCulture),
            _ => day + " + " + days.ToString(CultureInfo.InvariantCulture),
        };

        return "((" + counted + ")::timestamp AT TIME ZONE 'UTC')";
    }

    // PostgreSQL reads '-03:00' with the sign the other way round, and says nothing (093). SQL has no way to raise an
    // error in an expression, so a text of another shape than a name becomes one that PostgreSQL refuses: a zone of
    // POSIX that opens '<' and never closes it. A missing name stays missing. "C" is for a column of a collation that
    // takes no regular expression.
    private static string NameOrRefused(string zone) =>
        "CASE WHEN "
        + zone
        + " COLLATE \"C\" ~ '"
        + TimeZoneShape.Pattern
        + "' THEN "
        + zone
        + " ELSE '<' || replace("
        + zone
        + ", '>', '') END";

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
        rowLock.Purpose switch
        {
            RowLockPurpose.Delete => " FOR UPDATE",
            RowLockPurpose.Update => " FOR NO KEY UPDATE",
            RowLockPurpose.Read => " FOR SHARE",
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
                sb.Append(RenderWhere(collection.Rows, numbered));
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
        + PerRow(compute)
        + " OFFSET 0) "
        + Quote(compute.Alias);

    // Always true. What it reads makes the subquery one of the row, which is then computed again for each. All that tells
    // the rows apart is there: the plan may keep what the subquery gave for a value that it saw before (Memoize), or
    // compute it before a join that repeats the row.
    private string PerRow(ComputeJoin compute)
    {
        var own = string.Concat(
            compute.PerRowOf.Select(x => RenderExpr(x, numbered: true) + " IS NULL OR ")
        );

        // The rows around are read by a function, since the plan takes away 'IS NULL OR TRUE' before it looks for what the
        // query reads of them.
        List<string> conditions =
        [
            .. own.Length > 0 ? ["(" + own + "TRUE)"] : Array.Empty<string>(),
            .. compute.PerRowAround.Select(x =>
                "num_nulls(" + RenderExpr(x, numbered: true) + ") >= 0"
            ),
        ];

        return conditions.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", conditions);
    }

    // An array of records. What it is read as has to be of the very types, so each value is converted.
    protected override string RenderPackedRows(PackedRowsExpr rows) =>
        "array_agg(ROW("
        + string.Join(
            ", ",
            rows.Columns.Select(x =>
                $"CAST({RenderExpr(x, numbered: true)} AS {TypeOfColumn(x.Stored)})"
            )
        )
        + "))";

    protected override string RenderPackedSource(PackedSource source) =>
        $"unnest({RenderExpr(source.Value, numbered: true)}) AS {Quote(source.Name)}("
        + string.Join(
            ", ",
            source.Columns.Select(x => Quote(x.Name) + " " + TypeOfColumn(x.Stored))
        )
        + ")";

    // By a function: the plan takes away 'IS NULL OR TRUE' before it looks for what a query reads of the rows around it.
    protected override string RenderReadOfRow(string column) => "num_nulls(" + column + ") >= 0";

    private string TypeOfColumn(StoredType stored) =>
        ColumnCast.Of(stored)?.Sql ?? TypeName(stored.Value.Name);

    // A sum and a count are wider here than in C#, so they are made its type, which fails where C# overflows. One of
    // which the wider type is asked stays as it is.
    protected override string RenderAggregate(
        AggregateExpr aggregate,
        string value,
        AggregateFilter filters,
        IReadOnlyList<(string Sql, GoodbType Type)> distinctParts
    )
    {
        var filter = filters.Clause;

        return aggregate.Function switch
        {
            AggregateFunction.Count when aggregate.IsDistinct => DistinctCount(
                aggregate,
                value,
                filters,
                distinctParts
            ),
            AggregateFunction.Count => Counted(aggregate, "count(*)" + filter),
            AggregateFunction.Any => "(count(*)" + filter + " > 0)",
            AggregateFunction.All => "(count(*)" + filter + " = 0)",
            AggregateFunction.Min => "min(" + value + ")" + filter,
            AggregateFunction.Max => "max(" + value + ")" + filter,
            AggregateFunction.Sum => Sum(aggregate, value, filter),
            _ => Average(aggregate, value, filter),
        };
    }

    // C# adds up single precision in double precision.
    private string Sum(AggregateExpr aggregate, string value, string filter)
    {
        var sum = "COALESCE(sum(" + Widened(aggregate.ValueType, value) + ")" + filter + ", 0)";

        // A column of whole numbers may be of any type of the database, and so its sum.
        return
            aggregate.Type.Name is "Int" or "Long" or "Float"
            || (aggregate.Type == GoodbType.Decimal && aggregate.ValueType.IsInteger)
            ? "CAST(" + sum + " AS " + TypeName(aggregate.Type) + ")"
            : sum;
    }

    private static string Counted(AggregateExpr aggregate, string count) =>
        aggregate.Type.Name == "Long" ? count : "CAST(" + count + " AS integer)";

    private static string DistinctCount(
        AggregateExpr aggregate,
        string value,
        AggregateFilter filters,
        IReadOnlyList<(string Sql, GoodbType Type)> distinctParts
    )
    {
        var target =
            distinctParts.Count > 1
                ? "(" + string.Join(", ", distinctParts.Select(x => x.Sql)) + ")"
                : value;

        var nonNull = Counted(aggregate, "count(DISTINCT " + target + ")" + filters.Clause);

        if (!aggregate.DistinctIncludesNull || distinctParts.Count > 1)
        {
            return nonNull;
        }

        return "("
            + nonNull
            + " + CASE WHEN count(*)"
            + filters.OfNulls
            + " > 0 THEN 1 ELSE 0 END)";
    }

    protected override bool WritesAveragedValueTwice(AggregateExpr average) => true;

    // The sum over the count, both NULL-skipping, which is NULL for no value: nothing is divided by zero.
    private static string Average(AggregateExpr aggregate, string value, string filter)
    {
        var count = "count(" + value + ")" + filter;

        if (aggregate.Type == GoodbType.Decimal)
        {
            return "round((sum("
                + value
                + ")"
                + filter
                + " + "
                + ExactZero
                + ") / "
                + count
                + ", "
                + QuotientScale
                + ")";
        }

        var average =
            "CAST(sum("
            + Widened(aggregate.ValueType, value)
            + ")"
            + filter
            + " AS double precision) / "
            + count;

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

    private static string RenderDuplicateMismatch(
        string prefix,
        string positionSql,
        string value
    ) =>
        "CASE WHEN CAST(concat('"
        + prefix
        + "', "
        + positionSql
        + ", '|') AS boolean) THEN "
        + value
        + " END";

    /// <summary>The call of a function of a text, in a query and in a check (124), over what is already written.</summary>
    public static string TextCall(TextFunction function, string text, string argument) =>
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
}
