using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The SQLite dialect renderer (005 D5–D10): double-quoted identifiers, named <c>@pN</c> placeholders
/// (Microsoft.Data.Sqlite binds by name — reliable regardless of order), no <c>::</c> casts, type affinities
/// (TEXT/INTEGER/REAL/BLOB), and no schema concept — a module schema is folded
/// into the table name (<c>"app"."user"</c> → <c>"app_user"</c>) and <c>CREATE SCHEMA</c> renders to nothing.
/// <c>RETURNING</c> is kept (SQLite ≥ 3.35).
/// </summary>
internal sealed class SqliteRenderer : SqlDialectRendererBase
{
    public const string DecimalCollation = "goodb_decimal";

    // JSON holds no bytes, which travel as their hexadecimal text (054).
    protected override string ItemValue(string value, StoredType type) =>
        type.Value.IsBinary ? "unhex(" + value + ")" : base.ItemValue(value, type);

    // A list is bound as a JSON array, so the lists are joined by the place of the item in each. 'CROSS JOIN' keeps
    // the first list outside, and the 'LIMIT' keeps each other one a table of its own, which SQLite indexes by place:
    // left to choose, it may join them in an order that reads every combination of the items.
    protected override (string Source, IReadOnlyList<string> Values, string Ordinal) ItemRows(
        IReadOnlyList<int> placeholders
    )
    {
        var others = placeholders
            .Skip(1)
            .Select(
                (x, i) =>
                    $" CROSS JOIN (SELECT key, value FROM json_each({Placeholder(x)}) LIMIT -1) AS __items{i + 1}"
                    + $" ON __items{i + 1}.key = __items0.key"
            );

        var source =
            $"json_each({Placeholder(placeholders[0])}) AS __items0" + string.Concat(others);

        var values = placeholders.Select((_, i) => $"__items{i}.value").ToList();

        return (source, values, "__items0.key");
    }

    // Beside a window function (a position, a key counted twice) SQLite looks for no index over the lists, and reads every
    // combination of the items. The 'LIMIT' keeps the join in a query of its own, where it does.
    protected override string InsertedItems(IReadOnlyList<int> placeholders)
    {
        var (source, values, order) = ItemRows(placeholders);
        var columns = string.Concat(values.Select((x, i) => $", {x} AS c{i}"));

        return $"(SELECT {order} AS n{columns} FROM {source} LIMIT -1) AS __items";
    }

    // PostgreSQL refuses to change a row twice in one statement (21000); SQLite takes the last, so the items are
    // numbered by their key in list order, and the statement fails at the second item with a duplicate key. A key with
    // a NULL meets no row, and nor does a row outside a partial index (063).
    protected override (string Source, IReadOnlyList<string> Values) InsertedRows(
        InsertStatement insert,
        InsertedRows rows
    )
    {
        var (baseSource, baseValues) = base.InsertedRows(insert, rows);

        if (!ListUpsertDuplicates.NeedsMarkerOnSqlite(insert))
        {
            return (baseSource, baseValues);
        }

        var conflict = insert.OnConflict!;
        var key = conflict.Key.Select(x => Position(insert.Columns, x)).ToList();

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

        var parts = key.Select(x =>
                conflict.SameNulls.Count > 0 && isInIndex is null
                    ? AsStored(insert, conflict, values, x)
                    : values[x]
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

        return (
            source,
            [
                .. values.Select(
                    (x, i) =>
                        i == first
                            ? "CASE WHEN "
                                + string.Join(" AND ", conflicts)
                                + $" THEN {RenderDuplicateMismatch(prefix, ordinal)} ELSE {x} END"
                            : x
                ),
            ]
        );
    }

    // The condition reads the columns by their names, so the rows are given those of the table before it is asked.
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

    // Each value gets the type and the collation of its column, by which the condition compares it. A column that the
    // insert leaves out has no value: without it here, SQLite would read its name in quotes as a text.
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
            var written = Position(insert.Columns, x.Column);

            return AsStored(written < 0 ? "NULL" : values[written], x.Stored)
                + " AS "
                + Quote(x.Column);
        });

        return $"(SELECT {string.Join(", ", columns)}, {ItemOrder} AS {ordinal} FROM {source}) AS {QualifyTable(insert.Table)}";
    }

    protected override string RenderKeptKeyValue(SqlValue value, ColumnExpr column) =>
        AsStored(RenderValue(value), column.Stored);

    // The value that an item gives a column, compared as the column compares it.
    private string AsStored(
        InsertStatement insert,
        ConflictResolution conflict,
        IReadOnlyList<string> values,
        int position
    ) =>
        conflict.Columns.FirstOrDefault(x => x.Column == insert.Columns[position]) is { } column
            ? AsStored(values[position], column.Stored)
            : values[position];

    private string AsStored(string value, StoredType type) =>
        type.Value == GoodbType.Decimal
            ? $"CAST({value} AS TEXT) COLLATE {DecimalCollation}"
            : $"CAST({value} AS {TypeName(type.Value.Name)})";

    private static int Position(IReadOnlyList<string> columns, string column)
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

    /// <summary>
    /// Renders an insert from a list as the insert of one item (080 FR-013), replacing every
    /// <see cref="RowValueExpr"/> with its parameter placeholder and dropping window partitioning on positions.
    /// </summary>
    public string RenderSingleRowInsert(InsertStatement insert)
    {
        var rows = insert.Rows!;

        var rewriter = new SqlRewriter(
            static x => x,
            row => new ParamExpr(rows.Binds[row.Column], row.Stored.Value)
        );

        SqlValue RewriteValue(SqlValue value) =>
            value switch
            {
                ComputedValue c => c with { Expr = rewriter.Rewrite(c.Expr) },
                NextPositionValue n => n with
                {
                    OfOwner = rewriter.Rewrite(n.OfOwner),
                    PartitionedBy = null,
                },
                SharedPartValue s => new SharedPartValue(
                    RewriteValue(s.Value),
                    [
                        .. s.Tests.Select(t =>
                            t with
                            {
                                Claimed = rewriter.Rewrite(t.Claimed),
                                Held = rewriter.Rewrite(t.Held),
                            }
                        ),
                    ]
                ),
                _ => value,
            };

        var single = insert with
        {
            Values = [.. insert.Values.Select(RewriteValue)],
            Rows = null,
            OrderByItem = null,
        };

        return RenderInsert(single);
    }

    /// <summary>
    /// Checks before the first row is written that no two items of the list share a conflict target when updating on
    /// conflict (080 FR-013). Returns null when the statement does not update on conflict.
    /// </summary>
    public string? RenderDuplicateTargetCheck(InsertStatement insert)
    {
        if (!ListUpsertDuplicates.NeedsMarkerOnSqlite(insert))
        {
            return null;
        }

        var conflict = insert.OnConflict!;
        var rows = insert.Rows!;
        var key = conflict.Key.Select(x => Position(insert.Columns, x)).ToList();

        var (source, values) = base.InsertedRows(insert, rows);

        var parts = key.Select(x => AsStored(insert, conflict, values, x));

        var prefix = ListUpsertDuplicates.PrefixOf(insert, conflict);

        return $"SELECT max(CASE WHEN __rn = 2 THEN {RenderDuplicateMismatch(prefix, "__n")} ELSE 0 END)"
            + $" FROM (SELECT row_number() OVER (PARTITION BY {string.Join(", ", parts)} ORDER BY {ItemOrder}) AS __rn, {ItemOrder} AS __n FROM {source})";
    }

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

    // The same characters as PostgreSQL trims.
    private const string WhiteSpace =
        "char(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288)";
    private const string FirstDate = "0001-01-01";

    private const string LastDate = "9999-12-31";

    public static readonly SqliteRenderer Instance = new();

    public override string EnumMember => "Sqlite";

    public override bool RendersCreateSchema => false;

    public override bool LocksRows => false;

    protected override bool ComputesAssignmentsRowByRow => true;

    // SQLite accepts OFFSET only after LIMIT.
    protected override string UnboundedLimit => " LIMIT -1";

    // SQLite cannot add a constraint to a table that exists.
    protected override bool DeclaresForeignKeysInTable => true;

    public override DatabaseName Database => DatabaseName.Sqlite;

    public override string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"") + "\"";

    // Only 'INTEGER PRIMARY KEY' on the column is numbered, and AUTOINCREMENT keeps the key of a deleted row from
    // being given again, as PostgreSQL does.
    protected override string RenderGenerated(ColumnDef column, ConstraintDef? key) =>
        (key is null ? string.Empty : " CONSTRAINT " + Quote(key.Name))
        + " PRIMARY KEY AUTOINCREMENT";

    protected override bool IsDeclaredByColumn(
        ConstraintDef constraint,
        CreateTableStatement table
    ) => constraint.Kind == ConstraintIrKind.PrimaryKey && table.Columns.Any(x => x.IsGenerated);

    // SQLite has no schemas: fold the module schema into a single prefixed, quoted table identifier.
    public override string QualifyTable(TableRef table) => Quote(TableName(table));

    /// <summary>
    /// Inline column-level <c>CONSTRAINT ... REFERENCES ... [ON DELETE ...] [DEFERRABLE ...]</c> for <c>ALTER TABLE ... ADD COLUMN</c>.
    /// </summary>
    public string ColumnReferenceClause(ForeignKeyDef key) =>
        $" CONSTRAINT {Quote(key.Name)} REFERENCES {QualifyTable(key.References)} "
        + $"({Quote(key.Columns[0].Referenced)}){DeleteRuleClause(key)}{CheckTimeClause(key.CheckTime)}";

    /// <summary>The name of the table of a module schema, which SQLite compares ignoring case.</summary>
    // A name from @table is the whole name. A module name holds no dot, so otherwise the first one always separates
    // the module from the entity (027).
    public static string TableName(TableRef table) =>
        table.Schema is null || table.IsNameExplicit ? table.Name : table.Schema + "." + table.Name;

    // A null is apart from every value in an index of SQLite, so it takes a value there, and a second place tells it from
    // a row that has that value (101).
    public override IReadOnlyList<IndexKeyPart> IndexKeyParts(IndexColumn key)
    {
        if (!key.HasSameNulls)
        {
            return base.IndexKeyParts(key);
        }

        return
        [
            new IndexKeyPart(Filled(IndexKey(key), key.IsDecimal), null, key.Descending),
            new IndexKeyPart(KeyInStatement(key) + " IS NULL", null, Descending: false),
        ];
    }

    /// <summary>
    /// Whether it is written with a query of its own, which SQLite takes in a statement and not in an index. It is asked of
    /// the text, so that no form that is written so is left out.
    /// </summary>
    public bool HoldsQuery(SqlExpr expression)
    {
        var sql = RenderExpr(expression, numbered: false);
        var at = 0;

        while (at < sql.Length)
        {
            var piece = SqlPieces.At(sql, at, DatabaseName.Sqlite);

            if (
                piece.Kind == SqlPieceKind.Word
                && string.Equals(
                    sql.Substring(at, piece.End - at),
                    "SELECT",
                    System.StringComparison.OrdinalIgnoreCase
                )
            )
            {
                return true;
            }

            at = piece.End;
        }

        return false;
    }

    protected override string CollatedKey(string sql, bool isDecimal) =>
        isDecimal ? RenderOperand(sql, GoodbType.Decimal) : sql;

    // SQLite searches an index over an expression only by that expression.
    protected override string RenderSameKeyValue(string column, string value, GoodbType type)
    {
        var isDecimal = type == GoodbType.Decimal;

        return $"({Filled(column, isDecimal)} = {Filled(value, isDecimal)} AND ({column} IS NULL) = ({value} IS NULL))";
    }

    private static string Filled(string sql, bool isDecimal) =>
        isDecimal ? $"ifnull({sql}, '0') COLLATE {DecimalCollation}" : $"ifnull({sql}, '')";

    // SQLite has one set of names for every table, so a derived name carries the module as that of the table does.
    public override string IndexName(TableRef table, IndexDef index) =>
        index.IsNameWhole || table.Schema is null || table.IsNameExplicit
            ? index.Name
            : table.Schema + "." + index.Name;

    protected override string RenderCreateIndex(CreateIndexStatement create) =>
        create.Index.IsPostgreSqlOnly ? string.Empty : base.RenderCreateIndex(create);

    protected override string RenderTableExists(TableExistsStatement exists) => string.Empty;

    protected override string Placeholder(int index) =>
        "@p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected override string WrittenLiteral(SqlBind bind) => SqliteWrittenLiteral.Of(bind);

    // SQLite finds a view by its name in any case.
    public override bool KeepsRowsOfViews => false;

    public override string RefuseRowSecurityUnder(KeptRows view) => string.Empty;

    public override string RefuseRowSecurityUnderAny(
        IReadOnlyList<KeptRows> views,
        RowSecurityAsked asked
    ) => string.Empty;

    public override string ViewExists(TableRef view, bool isMaterialized) =>
        $"SELECT 1 FROM main.sqlite_schema WHERE type = 'view' AND name = '{TableName(view).Replace("'", "''")}' COLLATE NOCASE";

    public override string ParameterCast(string dslType) => string.Empty;

    protected override string RenderMapItem(MapItemExpr item, string map, string key) =>
        $"goodb_map_get({map}, {key})";

    // The driver stores a Uuid in upper case. The provider registers the functions that read a text on every connection.
    protected override string RenderTextCast(TextCastExpr cast, string operand) =>
        cast.ReadsText ? "goodb_text_" + cast.To.Name.ToLowerInvariant() + "(" + operand + ")"
        : cast.From.Name == "Uuid" ? "lower(" + operand + ")"
        : "CAST(" + operand + " AS TEXT)";

    // 089: provider functions parse the stored JSON bytes directly so keys, duplicate keys, and numbers agree with PostgreSQL.
    protected override string RenderJsonValue(JsonValueExpr json, string document)
    {
        var function = json.Kind switch
        {
            JsonValueKind.String => "goodb_json_string",
            JsonValueKind.Bool => "goodb_json_bool",
            JsonValueKind.Byte => "goodb_json_byte",
            JsonValueKind.Short => "goodb_json_short",
            JsonValueKind.Int => "goodb_json_int",
            JsonValueKind.Long => "goodb_json_long",
            JsonValueKind.Float => "goodb_json_float",
            JsonValueKind.Double => "goodb_json_double",
            JsonValueKind.Decimal => "goodb_json_decimal",
            _ => throw new NotSupportedException(
                $"Unsupported JSON value target kind '{json.Kind}'."
            ),
        };

        var keys = string.Join(", ", json.Keys.Select(JsonKeyLiteral));

        return $"{function}({document}, {keys})";
    }

    // A column holds the text that the JSON of a collection writes, and a Bool as 1 or 0.
    protected override string RenderKeyText(string value, GoodbType type) =>
        $"CAST({value} AS TEXT)";

    protected override string RenderCollectionQuestion(
        CollectionQuestionExpr question,
        string column,
        string sought
    )
    {
        var collection = ValueCollectionType.Of(question.Type.Name)!;
        var suffix = collection.Element == "Decimal" ? "_decimal" : string.Empty;

        return question.Question switch
        {
            CollectionQuestion.Contains => $"goodb_contains{suffix}({column}, {sought})",
            CollectionQuestion.ContainsKey => $"goodb_map_contains({column}, {sought})",
            _ when collection.IsMap => $"goodb_map_count({column})",
            _ => $"json_array_length({column})",
        };
    }

    // SQLite has no operator for these; the provider registers the functions on every connection.
    protected override string RenderCollectionChange(
        CollectionChangeExpr change,
        string column,
        string operand,
        string value
    )
    {
        // A Decimal is one value however many zeros it is written with.
        var suffix =
            ValueCollectionType.Of(change.Type.Name)?.Element == "Decimal"
                ? "_decimal"
                : string.Empty;

        return change.Operation switch
        {
            CollectionOperation.Union => $"goodb_union{suffix}({column}, {operand})",
            CollectionOperation.Concat => $"goodb_concat({column}, {operand})",
            CollectionOperation.Except => $"goodb_except{suffix}({column}, {operand})",
            CollectionOperation.Put => $"goodb_map_put({column}, {operand}, {value})",
            _ => $"goodb_map_remove({column}, {operand})",
        };
    }

    // A Decimal is TEXT, to keep its 28 digits; the provider registers this collation on every connection.
    protected override string RenderOperand(string sql, GoodbType type) =>
        type == GoodbType.Decimal ? sql + " COLLATE " + DecimalCollation : sql;

    // An explicit COLLATE decides how every expression around it compares, up to the next subquery. A text that is
    // compared or sorted around a Decimal comparison would otherwise be compared as a number.
    protected override string Isolate(string comparison, GoodbType type) =>
        type == GoodbType.Decimal ? "(SELECT " + comparison + ")" : comparison;

    // SQLite converts a text to the affinity of an INTEGER column it is compared with, which is a floating-point
    // number, so beside a Decimal the whole number is made the text instead. Beside a real number SQLite would compare
    // the whole number exactly, which C# does not: it converts it first.
    protected override string RenderComparedWhole(string sql, ComparedWholeExpr whole) =>
        RenderCast(sql, whole.From, whole.To);

    // SQLite seeks a row of values in an index by its columns alone, and by none where the first one has a collation or is
    // computed. That value is bounded by itself there, which the index serves (122).
    protected override string RenderRows(RowComparisonExpr rows, bool numbered)
    {
        var exact = base.RenderRows(rows, numbered);
        var first = rows.Pairs[0];

        if (first.Left is ColumnExpr && first.Type != GoodbType.Decimal)
        {
            return exact;
        }

        var bound = first with
        {
            Operator =
                rows.Operator == ComparisonOperator.Less
                    ? ComparisonOperator.LessOrEqual
                    : ComparisonOperator.GreaterOrEqual,
        };

        return "(" + RenderComparison(bound, numbered) + " AND " + exact + ")";
    }

    // As a text, an integer column is out of reach of its index, so an equality first narrows the rows to the one
    // whole number the other side can be equal to.
    protected override string RenderComparison(ComparisonExpr comparison, bool numbered)
    {
        var exact = base.RenderComparison(comparison, numbered);

        if (comparison.Operator != ComparisonOperator.Equal)
        {
            return exact;
        }

        var (left, right) = (comparison.Left, comparison.Right);

        return (WholeColumn(left), WholeColumn(right)) switch
        {
            ({ } column, null) when IsFlat(right) => Narrowed(
                column,
                " = " + AsWhole(RenderExpr(right, numbered)),
                exact
            ),
            (null, { } column) when IsFlat(left) => Narrowed(
                column,
                " = " + AsWhole(RenderExpr(left, numbered)),
                exact
            ),
            _ => exact,
        };
    }

    // Narrowing writes the other side a second time. A side that can hold a condition, and so another comparison that
    // narrows, would double with every level, and is compared without narrowing.
    private static bool IsFlat(SqlExpr side) =>
        side switch
        {
            ColumnExpr
            or HeldValueExpr
            or ParamExpr
            or LiteralExpr
            or WrittenValueExpr
            or OneExpr => true,
            GroupExpr group => IsFlat(group.Inner),
            ComparedWholeExpr whole => IsFlat(whole.Operand),
            CastExpr cast => IsFlat(cast.Operand),
            TextCastExpr cast => IsFlat(cast.Operand),
            FitExpr fit => IsFlat(fit.Operand),
            NegateExpr negation => IsFlat(negation.Operand),
            ArithmeticExpr sum => IsFlat(sum.Left) && IsFlat(sum.Right),
            CoalesceExpr coalesce => IsFlat(coalesce.Value) && IsFlat(coalesce.Fallback),
            TextFunctionExpr { Function: TextFunction.Length or TextFunction.ByteLength } length =>
                IsFlat(length.Text),
            _ => false,
        };

    protected override string RenderMembership(InListExpr membership, bool numbered)
    {
        var exact = base.RenderMembership(membership, numbered);

        if (membership.Negated || WholeColumn(membership.Operand) is not { } column)
        {
            return exact;
        }

        var list = numbered ? Bound(membership.List.Index) : Marked(membership.List.Index);
        var wholes = " IN (SELECT " + AsWhole("value") + " FROM json_each(" + list + "))";

        return Narrowed(column, wholes, exact);
    }

    // The column of an integer that is compared as a Decimal, which is the one an index can be on.
    private static ColumnExpr? WholeColumn(SqlExpr operand) =>
        operand switch
        {
            GroupExpr group => WholeColumn(group.Inner),
            ComparedWholeExpr { Operand: ColumnExpr column } whole
                when whole.To == GoodbType.Decimal => column,
            _ => null,
        };

    private static string AsWhole(string sql) => "CAST(" + sql + " AS INTEGER)";

    private string Narrowed(ColumnExpr column, string match, string exact) =>
        "(" + RenderExpr(column) + match + " AND " + exact + ")";

    // A function of the provider, which fails with the text it is given.
    protected override string RenderMismatch(string failure, string value) =>
        "goodb_shared_part_mismatch('" + failure + "')";

    // SQLite matches no conflict target that names the column of an 'INTEGER PRIMARY KEY' beside others: the name is
    // read as the rowid, and the index of the constraint holds the column.
    protected override void AppendConflict(
        StringBuilder sb,
        TableRef table,
        ConflictResolution conflict
    )
    {
        if (conflict.PrimaryKey is { } key && conflict.Key.Count > 1 && NamesRowId(conflict, key))
        {
            AppendConflictOfRowId(sb, table, conflict, key.Column);
        }
        else
        {
            base.AppendConflict(sb, table, conflict);
        }
    }

    // The key alone is the target, which the row of the conflict has in common, and the statement fails when it differs
    // in another column of the target, as PostgreSQL fails it over the primary key.
    private void AppendConflictOfRowId(
        StringBuilder sb,
        TableRef table,
        ConflictResolution conflict,
        string key
    )
    {
        var row = conflict.Update is { } named ? Quote(named.RowAlias) : QualifyTable(table);

        var same = string.Join(
            " AND ",
            conflict
                .Key.Where(x => x != key)
                .Select(x => row + "." + Quote(x) + " = excluded." + Quote(x))
        );

        var refusal = TextLiteral("UNIQUE constraint failed: " + TableName(table) + "." + key);

        var assignments = conflict.Update is { } update
            ? RenderAssignments(update.Assignments)
            : Quote(key) + " = " + Quote(key);

        // Without an assignment the row is left as it is: the condition is false for the row of the target.
        var written =
            conflict.Update is null ? "0"
            : conflict.Update.Condition is { } updateCondition
                ? "(" + RenderExpr(updateCondition) + ")"
            : "1";

        sb.Append(" ON CONFLICT (")
            .Append(Quote(key))
            .Append(") DO UPDATE SET ")
            .Append(assignments)
            .Append(" WHERE CASE WHEN ")
            .Append(same)
            .Append(" THEN ")
            .Append(written)
            .Append(" ELSE goodb_unique_violation(")
            .Append(refusal)
            .Append(") END");
    }

    private bool NamesRowId(ConflictResolution conflict, PrimaryKeyColumn key) =>
        conflict.Key.Contains(key.Column) && TypeName(key.DslType) == "INTEGER";

    protected override string RenderFilled(string literal) =>
        literal == ColumnDefaults.Now ? NativeFunc("now")
        : literal == ColumnDefaults.EmptyArray ? "'[]'"
        // A text is left as it is, whatever it holds.
        : literal.StartsWith("'", System.StringComparison.Ordinal) ? literal
        : BareLiterals(literal);

    protected override string RenderCallDefault(string call) => "(" + call + ")";

    // SQLite takes an expression as a default only in parentheses.
    protected override string RenderColumnDefault(string literal) =>
        literal == ColumnDefaults.Now ? "(" + RenderFilled(literal) + ")" : RenderFilled(literal);

    // A Decimal is a text, which its functions take.
    protected override string RenderOne(GoodbType type) => type == GoodbType.Decimal ? "'1'" : "1";

    // SQLite's own operators compute a text as a floating-point number, so a Decimal is computed by functions that
    // the provider registers on every connection.
    protected override string RenderArithmetic(
        ArithmeticExpr arithmetic,
        string left,
        string right
    ) =>
        arithmetic.Type == GoodbType.Decimal
            ? "goodb_decimal_" + Function(arithmetic.Operator) + "(" + left + ", " + right + ")"
            : base.RenderArithmetic(arithmetic, left, right);

    protected override string RenderDays(ArithmeticExpr arithmetic, string left, string right) =>
        Days(arithmetic, left, right);

    /// <summary>
    /// A date with a number of days, or the days between two dates, by functions that the provider registers on every
    /// connection: <c>date()</c> gives NULL for a day after the last one.
    /// </summary>
    public static string Days(ArithmeticExpr arithmetic, string left, string right) =>
        arithmetic.Type == GoodbType.Int ? "goodb_days_between(" + left + ", " + right + ")"
        : arithmetic.Operator == ArithmeticOperator.Add
            ? "goodb_add_days(" + left + ", " + right + ")"
        : "goodb_add_days(" + left + ", - (" + right + "))";

    protected override string RenderMoved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    ) => Moved(arithmetic, unit, instant, count);

    /// <summary>
    /// An instant with a duration, by a function that the provider registers on every connection: <c>strftime()</c> keeps
    /// three digits after the second, and gives NULL for an instant after the last one.
    /// </summary>
    public static string Moved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    )
    {
        var sign = arithmetic.Operator == ArithmeticOperator.Add ? string.Empty : "-";

        var seconds =
            unit != DurationUnit.Second ? $"{sign}{(int)unit} * ({count})"
            : sign.Length == 0 ? count
            : $"- ({count})";

        return $"goodb_add_seconds({instant}, {seconds})";
    }

    protected override string RenderNegation(NegateExpr negation, string operand) =>
        negation.Type == GoodbType.Decimal
            ? "goodb_decimal_neg(" + operand + ")"
            : base.RenderNegation(negation, operand);

    // LIKE ignores the case of ASCII letters, so texts are searched with instr and substr, which compare bytes.
    protected override string RenderTextFunction(
        TextFunction function,
        string text,
        string argument
    ) =>
        function switch
        {
            TextFunction.Contains => "(instr(" + text + ", " + argument + ") > 0)",
            TextFunction.StartsWith => "(instr(" + text + ", " + argument + ") = 1)",
            // SQLite cannot read a text backwards. The subquery names the text and the argument, so that each is
            // written once, however deep they are nested. A start before the text takes less than the argument is
            // long, so it never matches.
            TextFunction.EndsWith =>
                "(SELECT substr(\"v\", length(\"v\") - length(\"s\") + 1) = \"s\" FROM (SELECT "
                    + text
                    + " AS \"v\", "
                    + argument
                    + " AS \"s\") AS \"__end\")",
            TextFunction.ByteLength => "length(" + text + ")",
            TextFunction.ToLower => "lower(" + text + ")",
            TextFunction.ToUpper => "upper(" + text + ")",
            TextFunction.Trim => "trim(" + text + ", " + WhiteSpace + ")",
            _ => "length(" + text + ")",
        };

    // A date and a time are a text of one width, 'yyyy-MM-dd HH:mm:ss.ffffff'. A time alone is stored with another number
    // of digits, which a function of the provider writes.
    protected override string RenderMomentPart(string moment, MomentPart part) =>
        part switch
        {
            MomentPart.Date => "substr(" + moment + ", 1, 10)",
            MomentPart.Time => "goodb_time_of_day(" + moment + ")",
            MomentPart.Year => NumberAt(moment, 1, 4),
            MomentPart.Month => NumberAt(moment, 6, 2),
            MomentPart.Day => NumberAt(moment, 9, 2),
            _ => NumberAt(moment, 12, 2),
        };

    private static string NumberAt(string moment, int start, int length) =>
        AsWhole($"substr({moment}, {start}, {length})");

    // SQLite knows no zones, so the provider has the function, which takes a name of IANA alone.
    protected override string RenderInZone(InZoneExpr inZone, string instant, string zone) =>
        "goodb_in_zone(" + instant + ", " + zone + ")";

    protected override string RenderInstantOfPlace(
        InstantOfPlaceExpr instant,
        string day,
        string time,
        string zone
    ) => "goodb_instant(" + day + ", " + time + ", " + zone + ")";

    // A day is the start of the texts of its instants, so it comes before all of them. SQLite counts no day after the
    // last of the calendar and gives NULL, for which the last instant stands; before the first there is one.
    protected override string RenderUtcMidnight(string day, int days) =>
        days switch
        {
            0 => day,
            < 0 => DayAfter(day, days),
            _ => "coalesce(" + DayAfter(day, days) + ", " + TextLiteral(LastMicrosecond) + ")",
        };

    private static string DayAfter(string day, int days) =>
        "date(" + day + ", '" + days.ToString("+0;-0", CultureInfo.InvariantCulture) + " days')";

    // GLOB is the case-sensitive match SQLite has.
    protected override string RenderLike(string text, LikePattern pattern) =>
        text + " GLOB " + TextLiteral(string.Concat(pattern.Pieces.Select(Glob)));

    // SQLite holds no column to a range, so it stores the number and reading it as a byte fails, as the guide says.
    protected override string RenderByteRange(string sql) => sql;

    protected override string RenderFit(FitExpr fit, string operand) =>
        "goodb_decimal_fit(" + operand + ")";

    protected override string RenderCast(string sql, GoodbType from, GoodbType to) =>
        to == GoodbType.Decimal ? "CAST(" + sql + " AS TEXT)"
        // SQLite has no single precision; the provider registers this function on every connection.
        : to.Name == "Float" && from.NeedsConversionToCompareAs(to) ? "goodb_single(" + sql + ")"
        : to.IsReal && from.IsInteger ? "CAST(" + sql + " AS REAL)"
        : sql;

    // GLOB has no escape and brackets what it would otherwise read.
    private static string Glob(LikePiece piece) =>
        piece.Kind switch
        {
            LikePieceKind.AnyRun => "*",
            LikePieceKind.AnyCharacter => "?",
            _ => piece.Character is '*' or '?' or '['
                ? "[" + piece.Character + "]"
                : piece.Character.ToString(),
        };

    private static string Function(ArithmeticOperator operation) =>
        operation switch
        {
            ArithmeticOperator.Add => "add",
            ArithmeticOperator.Subtract => "sub",
            ArithmeticOperator.Multiply => "mul",
            ArithmeticOperator.Divide => "div",
            _ => "mod",
        };

    protected override string NativeFunc(string func) =>
        func switch
        {
            // The fixed format of SqliteDateTimeText; SQLite's clock stops at the millisecond.
            "now" => "strftime('%Y-%m-%d %H:%M:%f000', 'now')",
            _ => func + "()",
        };

    // The list travels as one JSON array.
    protected override string RenderInList(
        string operand,
        string placeholder,
        bool negated,
        GoodbType elementType,
        GoodbType type
    ) =>
        operand
        + (negated ? " NOT IN (" : " IN (")
        + "SELECT "
        + RenderOperand(Element(elementType, type), type)
        + " FROM json_each("
        + placeholder
        + "))";

    // A list has no affinity to convert its values, so they are made what the comparison is in here.
    private string Element(GoodbType elementType, GoodbType type) =>
        elementType.IsBinary ? "unhex(value)"
        : elementType.NeedsConversionToCompareAs(type) ? RenderCast("value", elementType, type)
        : "value";

    protected override ICheckSqlDialect CheckDialect(SqlExpr? expression) =>
        expression is null ? SqliteCheckSql.ForOperands : SqliteCheckSql.For(expression);

    /// <summary>A whole number that a definition converts, written as a statement converts it.</summary>
    // A Decimal is compared through its collation, which a statement states beside the comparison.
    public string DefinedWhole(string sql, ComparedWholeExpr whole) =>
        whole.To == GoodbType.Decimal
            ? RenderComparedWhole(sql, whole) + " COLLATE " + DecimalCollation
            : RenderComparedWhole(sql, whole);

    /// <summary>
    /// <paramref name="sql"/> with its date and time literals as SQLite stores them, without the type and offset that
    /// PostgreSQL needs.
    /// </summary>
    public static string BareLiterals(string sql)
    {
        var moments = Regex.Replace(sql, TimestampPattern, BareText);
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
    protected override IReadOnlyList<string> RenderCollection(
        CollectionItem collection,
        bool numbered
    )
    {
        var elements = ElementRows(collection);

        // The same terms in every aggregate keep the arrays aligned.
        var order = elements is { } rows
            ? OrderByClause(rows.Order, numbered)
            : OrderByClause(collection.Rows.OrderBy, numbered);

        var columns = collection.Columns.Select(
            (x, i) =>
                "json_group_array("
                + Transported(
                    elements is null ? RenderExpr(x, numbered) : Quote(ElementName(i)),
                    ((ExpressionItem)collection.Rows.Items[i]).ValueType
                )
                + order
                + ")"
        );

        var sb = new StringBuilder("(SELECT json_array(")
            .Append(string.Join(", ", columns))
            .Append(')');

        if (elements is { } derived)
        {
            sb.Append(" FROM (").Append(RenderBlock(derived.Rows, numbered)).Append(") \"__rows\"");
        }
        else
        {
            AppendSource(sb, collection.Rows, numbered);
            sb.Append(RenderWhere(collection.Rows, numbered));
        }

        sb.Append(')');

        return [sb.ToString(), .. Enumerable.Repeat("NULL", collection.Columns.Count - 1)];
    }

    // JSON holds no bytes, so they travel as their hexadecimal text (054). 'hex' of a NULL is the text of no bytes,
    // which would make an absent value an empty one.
    private static string Transported(string value, GoodbType? type) =>
        type is { IsBinary: true }
            ? "CASE WHEN " + value + " IS NOT NULL THEN hex(" + value + ") END"
            : value;

    // SQLite isolates Decimal comparisons/IN and EndsWith inside nested subqueries, so group aggregates inside them
    // must be hoisted to the grouped block first (087).
    protected override bool WrapsAggregateInSubquery(SqlExpr node) =>
        node switch
        {
            ComparisonExpr c => c.Type == GoodbType.Decimal,
            InExpr x => x.Type == GoodbType.Decimal,
            InListExpr x => x.Type == GoodbType.Decimal,
            TextFunctionExpr t => t.Function == TextFunction.EndsWith,
            _ => false,
        };

    // SQLite gives a 'now()' in a 'WITH' the time of its first read, which is later than that of the rest of the statement
    // (107). A value that is the same each time has it where the value is read, and so has what is computed from it.
    protected override SelectBlock LowerHeld(SelectBlock block)
    {
        if (block.Held.Count == 0)
        {
            return block;
        }

        var inPlace = new Dictionary<string, SqlExpr>(System.StringComparer.Ordinal);
        var held = new List<HeldBlock>();

        var rewriter = new SqlRewriter(
            static x => x,
            replaceHeld: x => inPlace.TryGetValue(x.Rows, out var value) ? value : x
        );

        foreach (var written in block.Held)
        {
            var rows = written with { Block = rewriter.Rewrite(written.Block) };

            if (rows.Value is { } value && IsSameButForNow(value))
            {
                inPlace[rows.Name] = new GroupExpr(value);
            }
            else
            {
                held.Add(rows);
            }
        }

        return inPlace.Count == 0
            ? block
            : rewriter.Rewrite(block with { Held = [] }) with
            {
                Held = [.. held],
            };
    }

    // SQLite has no lateral subquery, so the rows with the values computed for them are a step of their own, which is
    // materialized so that each value is computed once. What needs no value is applied in that step, which keeps
    // the order of the clauses.
    protected override SelectBlock Lower(SelectBlock block)
    {
        var current = base.Lower(block);

        var computed = new HashSet<string>(
            current.Joins.OfType<ComputeJoin>().Select(x => x.Alias),
            System.StringComparer.Ordinal
        );

        if (computed.Count == 0)
        {
            return current;
        }

        var (inStep, after, later) = Split(current.Joins, computed);

        var applied = current
            .Where.Where(x =>
                !SqlRewriter.Reads(x).Any(a => computed.Contains(a) || later.Contains(a))
            )
            .ToList();

        var step = new SelectBlock(current.From, [])
        {
            Joins = [.. inStep],
            Where = [.. applied, .. ReadsOfTheRowsAround(inStep)],
        };

        var root = current.From.Alias!;

        var around = current with
        {
            Joins = [.. after],
            Where = [.. current.Where.Except(applied)],
        };

        var lowered = BlockSealer.Seal(
            step,
            around,
            root,
            isMaterialized: true,
            writesComputed: true
        );

        var source = (BlockSource)lowered.From;

        // The values are now columns of the step, which has nothing left to compute. Those made of them are
        // computed by a step over it.
        var stepped = lowered with
        {
            From = source with
            {
                Block = source.Block with { Joins = [.. inStep.OfType<SqlJoin>()] },
            },
        };

        return Lower(stepped);
    }

    protected override string RenderPackedRows(PackedRowsExpr rows) =>
        "json_group_array(json_array("
        + string.Join(", ", rows.Columns.Select(x => RenderExpr(x, numbered: true)))
        + "))";

    protected override string RenderPackedSource(PackedSource source) =>
        "(SELECT "
        + string.Join(
            ", ",
            source.Columns.Select(
                (x, i) => $"json_extract(value, '$[{Invariant(i)}]') AS {Quote(x.Name)}"
            )
        )
        + $" FROM json_each({RenderExpr(source.Value, numbered: true)})) {Quote(source.Name)}";

    // 'IS NULL' would not do, as below.
    protected override string RenderReadOfRow(string column) =>
        $"({column} <> {column}) IS NOT TRUE";

    private static string Invariant(int value) =>
        value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Always true. A step that reads the rows around is made again for each of them. 'IS NULL' would not do: SQLite takes
    // it away, with what it reads, where the column is NOT NULL. Any type does, since only the reading counts.
    private static IEnumerable<SqlExpr> ReadsOfTheRowsAround(IEnumerable<SqlJoinClause> joins) =>
        joins
            .OfType<ComputeJoin>()
            .SelectMany(x => x.PerRowAround)
            .Distinct()
            .Select(x => new NotTrueExpr(
                new ComparisonExpr(x, ComparisonOperator.NotEqual, x, GoodbType.Int)
            ));

    // The joins of the step, in their order and before the values they give it, and those that wait for one of the
    // values of the step, directly or through another that waits. 'Later' are the aliases of the latter.
    private static (
        IReadOnlyList<SqlJoinClause> InStep,
        IReadOnlyList<SqlJoinClause> After,
        HashSet<string> Later
    ) Split(IReadOnlyList<SqlJoinClause> joins, HashSet<string> computed)
    {
        var tables = new List<SqlJoinClause>();
        var values = new List<SqlJoinClause>();
        var rest = new List<SqlJoinClause>();
        var later = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var join in joins)
        {
            // A condition on a value of the step is applied around it, so what comes after one waits too.
            var (alias, read, kept) = join switch
            {
                SqlJoin x => (x.Target.Alias!, [x.On], tables),
                ComputeJoin x => (x.Alias, (IEnumerable<SqlExpr>)[x.Value, .. x.After], values),
                _ => throw new System.NotSupportedException($"Unknown join: {join.GetType().Name}"),
            };

            if (
                read.SelectMany(SqlRewriter.Reads)
                    .Any(x => computed.Contains(x) || later.Contains(x))
            )
            {
                later.Add(alias);
                rest.Add(join);
            }
            else
            {
                kept.Add(join);
            }
        }

        return ([.. tables, .. values], rest, later);
    }

    protected override string RenderAggregate(
        AggregateExpr aggregate,
        string value,
        AggregateFilter filters,
        IReadOnlyList<(string Sql, GoodbType Type)> distinctParts
    )
    {
        var filter = filters.Clause;

        return (aggregate.Function, aggregate.ValueType == GoodbType.Decimal) switch
        {
            (AggregateFunction.Count, _) when aggregate.IsDistinct => DistinctCount(
                aggregate,
                value,
                filters,
                distinctParts
            ),
            (AggregateFunction.Count, _) => "count(*)" + filter,
            (AggregateFunction.Any, _) => "(count(*)" + filter + " > 0)",
            (AggregateFunction.All, _) => "(count(*)" + filter + " = 0)",
            (AggregateFunction.Sum, true) => "goodb_decimal_sum(" + value + ")" + filter,
            (AggregateFunction.Sum, false) when aggregate.Type == GoodbType.Decimal =>
                "goodb_decimal_sum(" + value + ")" + filter,
            (AggregateFunction.Average, true) => "goodb_decimal_avg(" + value + ")" + filter,
            (AggregateFunction.Min, true) => "goodb_decimal_min(" + value + ")" + filter,
            (AggregateFunction.Max, true) => "goodb_decimal_max(" + value + ")" + filter,
            (AggregateFunction.Min, _) => "min(" + value + ")" + filter,
            (AggregateFunction.Max, _) => "max(" + value + ")" + filter,
            (AggregateFunction.Sum, _) => Summed(
                aggregate,
                "COALESCE(sum(" + value + ")" + filter + ", 0)"
            ),
            _ => Single(
                aggregate,
                (
                    aggregate.ValueType.IsInteger
                        ? "CAST(sum(" + value + ")" + filter + " AS REAL)"
                        : "sum(" + value + ")" + filter
                )
                    + " / count("
                    + value
                    + ")"
                    + filter
            ),
        };
    }

    // A function of the provider makes the average of a Decimal, and reads the value once.
    protected override bool WritesAveragedValueTwice(AggregateExpr average) =>
        average.ValueType != GoodbType.Decimal;

    private string DistinctCount(
        AggregateExpr aggregate,
        string value,
        AggregateFilter filters,
        IReadOnlyList<(string Sql, GoodbType Type)> distinctParts
    )
    {
        if (distinctParts.Count > 1)
        {
            return "count(DISTINCT json_array("
                + string.Join(", ", distinctParts.Select(x => TransportedDistinct(x.Sql, x.Type)))
                + "))"
                + filters.Clause;
        }

        var nonNull =
            "count(DISTINCT " + RenderOperand(value, aggregate.ValueType) + ")" + filters.Clause;

        if (!aggregate.DistinctIncludesNull)
        {
            return nonNull;
        }

        return "("
            + nonNull
            + " + CASE WHEN count(*)"
            + filters.OfNulls
            + " > 0 THEN 1 ELSE 0 END)";
    }

    private static string TransportedDistinct(string value, GoodbType type) =>
        type == GoodbType.Decimal ? "goodb_decimal_key(" + value + ")" : Transported(value, type);

    // SQLite adds whole numbers in 64 bits and the others in double precision.
    private static string Summed(AggregateExpr aggregate, string sum) =>
        aggregate.Type.Name == "Int" ? "goodb_int(" + sum + ")" : Single(aggregate, sum);

    // SQLite computes in double precision.
    private static string Single(AggregateExpr aggregate, string value) =>
        aggregate.Type.Name == "Float" ? "goodb_single(" + value + ")" : value;

    // GoodbQL value type → SQLite column affinity (005 D6). Falls back to TEXT.
    private static readonly Dictionary<string, string> SqlMap = new(System.StringComparer.Ordinal)
    {
        ["String"] = "TEXT",
        ["Char"] = "TEXT",
        ["Byte"] = "INTEGER",
        ["Bytes"] = "BLOB",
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

    // Keys with line breaks use char(13)/char(10) concatenation so C# raw strings keep \r and \n exact on one line.
    private static string JsonKeyLiteral(string key)
    {
        if (key.IndexOf('\r') < 0 && key.IndexOf('\n') < 0)
        {
            return TextLiteral(key);
        }

        var parts = new List<string>();
        var chunk = new StringBuilder();

        foreach (var ch in key)
        {
            if (ch is '\r' or '\n')
            {
                if (chunk.Length > 0)
                {
                    parts.Add(TextLiteral(chunk.ToString()));
                    chunk.Clear();
                }

                parts.Add(ch == '\r' ? "char(13)" : "char(10)");
            }
            else
            {
                chunk.Append(ch);
            }
        }

        if (chunk.Length > 0)
        {
            parts.Add(TextLiteral(chunk.ToString()));
        }

        return string.Join(" || ", parts);
    }

    private static string RenderDuplicateMismatch(string prefix, string positionSql) =>
        "goodb_shared_part_mismatch('" + prefix + "' || " + positionSql + " || '|')";

    private static bool IsSameButForNow(SqlExpr value) =>
        SqlInspect.Any(value, static x => x is NowExpr)
        && !SqlInspect.CallsDatabase(value)
        && !SqlInspect.MayChange(value);
}
