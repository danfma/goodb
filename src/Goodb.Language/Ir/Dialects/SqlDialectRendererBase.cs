using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Shared statement-rendering for SQL dialects: walks the neutral <see cref="SqlStatement"/> IR and defers
/// every lexical choice to the dialect primitives (<see cref="Quote"/>, <see cref="Placeholder"/>,
/// <see cref="ParameterCast"/>, <see cref="NativeFunc"/>, <see cref="RenderOperand"/>, <see cref="TypeName"/>,
/// <see cref="QualifyTable"/>, <see cref="NullPlacement"/>). Concrete dialects override only what differs (005 D1).
/// </summary>
internal abstract class SqlDialectRendererBase : ISqlDialectRenderer
{
    private const string PositionColumn = "__n";
    private const string CombinedRowsName = "__rows";

    /// <summary>Delimits a bind number where the placeholder is numbered at run time.</summary>
    public const char Marker = '\u0001';

    // Delimits the index of a spliced conditional fragment list during Compose.
    private const char SpliceMarker = '\u0002';

    // Set on the copy of the renderer that writes one statement with its values.
    private Func<int, string>? _written;

    // Set on the copy of the renderer that composes a statement, holding conditional sub-blocks rendered inside expressions.
    private List<IReadOnlyList<SqlFragment>>? _spliced;

    // Set on the copy of the renderer that writes what is inside a block or a statement: the aliases of the tables
    // around it, whose columns it may read (093).
    private HashSet<string> _around = [];

    public abstract string EnumMember { get; }

    public abstract bool RendersCreateSchema { get; }

    public abstract bool LocksRows { get; }

    /// <summary>What a dialect writes to take a value for a column that it numbers itself.</summary>
    protected virtual string Overriding => string.Empty;

    /// <summary>What a dialect writes before an <c>OFFSET</c> that has no <c>LIMIT</c>.</summary>
    protected virtual string UnboundedLimit => string.Empty;

    /// <summary>What the dialect writes between the columns of a view and its query, with a space before it.</summary>
    protected virtual string ViewOptions => string.Empty;

    /// <summary>
    /// Whether the foreign keys are declared in <c>CREATE TABLE</c>, for a dialect that accepts a reference to a
    /// table that does not exist yet and cannot add one later. Otherwise they are added after every table exists.
    /// </summary>
    protected abstract bool DeclaresForeignKeysInTable { get; }

    /// <summary>The name that <c>database::thing</c> gives the database of the dialect.</summary>
    public abstract DatabaseName Database { get; }

    /// <summary>
    /// What orders the rows of <see cref="InsertedItems"/> as the items of the list are; not a place, which may count
    /// from another number.
    /// </summary>
    protected const string ItemOrder = "__items.n";

    public abstract string Quote(string identifier);

    public abstract string TypeName(string dslType);

    /// <summary>The positional placeholder for a one-based parameter index (e.g. <c>$1</c> or <c>?</c>).</summary>
    protected abstract string Placeholder(int index);

    // What stands for a bound value: its placeholder, or the text that was given for it.
    protected string Bound(int index) => _written is null ? Placeholder(index) : _written(index);

    public string RenderWritten(SqlStatement statement, IReadOnlyList<SqlBind> binds)
    {
        var writer = (SqlDialectRendererBase)MemberwiseClone();
        writer._written = x => WrittenLiteral(binds[x - 1]);

        return writer.Render(statement);
    }

    /// <summary>The literal that stands for a constant where nothing is bound.</summary>
    protected abstract string WrittenLiteral(SqlBind bind);

    private string WrittenLiteral(ConstantInput constant, string type) =>
        WrittenLiteral(new SqlBind(constant, GoodbType.From(type), Guards: []));

    public string CreateView(
        TableRef view,
        IReadOnlyList<string> columns,
        SqlStatement query,
        IReadOnlyList<SqlBind> binds,
        bool isMaterialized
    )
    {
        return isMaterialized && KeepsRowsOfViews
            ? $"CREATE MATERIALIZED VIEW {NamedView(view, columns)} AS {RenderWritten(query, binds)} WITH DATA"
            : $"CREATE VIEW {PlainView(view, columns, query, binds)}";
    }

    /// <summary>A view that keeps no rows, as it stands after the words that make it.</summary>
    protected string PlainView(
        TableRef view,
        IReadOnlyList<string> columns,
        SqlStatement query,
        IReadOnlyList<SqlBind> binds
    ) => $"{NamedView(view, columns)}{ViewOptions} AS {RenderWritten(query, binds)}";

    private string NamedView(TableRef view, IReadOnlyList<string> columns) =>
        $"{QualifyTable(view)} ({string.Join(", ", columns.Select(Quote))})";

    public abstract bool KeepsRowsOfViews { get; }

    /// <summary>
    /// Whether the values of an update are computed for a row after the rows before it were written, so that a query among
    /// them would read what the statement itself wrote (112).
    /// </summary>
    protected virtual bool ComputesAssignmentsRowByRow => false;

    public abstract string ViewExists(TableRef view, bool isMaterialized);

    public abstract string RefuseRowSecurityUnder(KeptRows view);

    public abstract string RefuseRowSecurityUnderAny(
        IReadOnlyList<KeptRows> views,
        RowSecurityAsked asked
    );

    public abstract string ParameterCast(string dslType);

    /// <summary>Spells out a native function call (e.g. <c>now</c> → <c>now()</c>).</summary>
    protected abstract string NativeFunc(string func);

    /// <summary>
    /// Writes an operand that is compared or sorted as <paramref name="type"/>: both sides of a comparison, the values
    /// of an <c>IN</c> and a term of <c>ORDER BY</c> pass through here. It is the one place a dialect that stores a
    /// type in another form has to change. <paramref name="type"/> is that of the comparison, which may not be the
    /// one the operand is stored as: an <c>Int</c> column compared with a <c>Decimal</c> arrives as <c>Decimal</c>.
    /// </summary>
    protected virtual string RenderOperand(string sql, GoodbType type) => sql;

    /// <summary>
    /// Writes a whole number, already written, as the database has to be given it to compare it as C# does.
    /// </summary>
    protected abstract string RenderComparedWhole(string sql, ComparedWholeExpr whole);

    /// <summary>
    /// The query that returns a row when a table exists; empty for a dialect that declares foreign keys in
    /// <c>CREATE TABLE</c>, which never asks.
    /// </summary>
    protected abstract string RenderTableExists(TableExistsStatement exists);

    /// <summary>Writes a comparison, without what keeps it apart from the expression around it.</summary>
    protected virtual string RenderComparison(ComparisonExpr comparison, bool numbered)
    {
        var (left, right) = RenderSides(
            comparison.Left,
            comparison.Right,
            comparison.Type,
            numbered
        );

        return left + " " + SqlOperator.Of(comparison.Operator) + " " + right;
    }

    /// <summary>
    /// Writes two operands that meet in a comparison made as <paramref name="type"/>, each as the database has to be
    /// given it for the other.
    /// </summary>
    protected virtual (string Left, string Right) RenderSides(
        SqlExpr left,
        SqlExpr right,
        GoodbType type,
        bool numbered
    ) => (RenderCompared(left, type, numbered), RenderCompared(right, type, numbered));

    /// <summary>Writes the membership of a value in the list bound as one parameter.</summary>
    protected virtual string RenderMembership(InListExpr membership, bool numbered) =>
        RenderInList(
            RenderCompared(membership.Operand, membership.Type, numbered),
            numbered ? Bound(membership.List.Index) : Marked(membership.List.Index),
            membership.Negated,
            membership.List.Type,
            membership.Type
        );

    /// <summary>Writes one side of a comparison made as <paramref name="type"/>.</summary>
    protected string RenderCompared(SqlExpr operand, GoodbType type, bool numbered) =>
        RenderOperand(RenderTested(operand, numbered), type);

    /// <summary>
    /// Keeps what a dialect writes to compare as <paramref name="type"/> from deciding how the expression around it
    /// compares. Every comparison that is a value, and not a condition of the statement, passes through here
    /// (default: nothing to do).
    /// </summary>
    protected virtual string Isolate(string comparison, GoodbType type) => comparison;

    /// <summary>
    /// What follows the direction of a key that can be NULL, so that NULL sorts as in C# <c>OrderBy</c>: first when
    /// ascending, last when descending. Empty where the database already does that.
    /// </summary>
    protected virtual string NullPlacement(bool descending) => string.Empty;

    /// <summary>Renders what a collection puts in the select list: exactly one entry per column (018).</summary>
    protected abstract IReadOnlyList<string> RenderCollection(
        CollectionItem collection,
        bool numbered
    );

    protected virtual string CreateSchema(string schema) =>
        "CREATE SCHEMA IF NOT EXISTS " + Quote(schema);

    public virtual string QualifyTable(TableRef table) =>
        table.Schema is null ? Quote(table.Name) : Quote(table.Schema) + "." + Quote(table.Name);

    public IReadOnlyList<SqlFragment> Compose(SqlStatement statement, bool placeholders)
    {
        var composer = new SqlComposer();

        switch (statement)
        {
            case SelectBlock block:
                var writer = (SqlDialectRendererBase)MemberwiseClone();
                writer._spliced = [];
                writer.ComposeResult(composer, block, placeholders);
                break;
            default:
                composer.Append(Render(statement));
                break;
        }

        return composer.Fragments();
    }

    public string Render(SqlStatement statement) =>
        statement switch
        {
            InsertStatement insert => RenderInsert(insert),
            SelectKeptRowsStatement kept => RenderSelectKeptRows(kept),
            InsertItemsStatement items => RenderInsertItems(items),
            DeleteItemsStatement items => RenderDeleteItems(items),
            SelectBlock block => RenderFixedSelect(block),
            DeleteStatement delete => RenderDelete(delete),
            UpdateStatement update => RenderUpdate(update),
            RefreshStatement refresh => RenderRefresh(refresh),
            CallStatement call => "SELECT " + RenderExpr(call.Call, numbered: true),
            CreateSchemaStatement createSchema => RendersCreateSchema
                ? CreateSchema(createSchema.Schema)
                : string.Empty,
            CreateTableStatement createTable => RenderCreateTable(createTable),
            AddForeignKeysStatement add => RenderAddForeignKeys(add),
            TableExistsStatement exists => RenderTableExists(exists),
            AddPolicyStatement add => RenderAddPolicy(add),
            CreateIndexStatement create => RenderCreateIndex(create),
            _ => throw new System.NotSupportedException(
                $"Unknown statement: {statement.GetType().Name}"
            ),
        };

    /// <summary>Writes a value that a statement stores in a column.</summary>
    protected virtual string RenderValue(SqlValue value) =>
        value switch
        {
            ParamValue p => Bound(p.Index)
                + (p.DslType is { } type ? ParameterCast(type) : string.Empty),
            FilledValue f => RenderFilled(f.Literal),
            ComputedValue c => RenderExpr(c.Expr),
            NextPositionValue n => RenderNextPosition(n),
            SharedPartValue s => RenderSharedPartTests(s),
            _ => throw new System.NotSupportedException($"Unknown value: {value.GetType().Name}"),
        };

    /// <summary>Writes what makes the statement fail with <paramref name="failure"/> when it is evaluated.</summary>
    /// <param name="failure">The text of the failure.</param>
    /// <param name="value">The value that would have been written, whose type the expression has to have.</param>
    protected abstract string RenderMismatch(string failure, string value);

    // CASE evaluates in order and stops, so a failure is reached only by a part that differs. A part that is NULL is
    // neither equal nor different, and is not compared.
    private string RenderSharedPartTests(SharedPartValue shared)
    {
        var value = RenderValue(shared.Value);

        var failures = shared.Tests.Select(x =>
            " WHEN "
            + RenderExpr(new ComparisonExpr(x.Claimed, ComparisonOperator.NotEqual, x.Held, x.Type))
            + " THEN "
            + RenderMismatch(x.Failure, value)
        );

        return "CASE" + string.Concat(failures) + " ELSE " + value + " END";
    }

    private string RenderNextPosition(NextPositionValue next) =>
        "COALESCE((SELECT max("
        + Quote(next.Column)
        + ") + 1 FROM "
        + QualifyTable(next.Table)
        + " WHERE "
        + RenderExpr(next.OfOwner)
        + "), "
        + next.Start.ToString(CultureInfo.InvariantCulture)
        + ")"
        + (next.PartitionedBy is { } owner ? PlaceAmong(owner) : string.Empty);

    // The place of the item among those of the list that have its owner, from zero.
    private string PlaceAmong(EquatableArray<SqlExpr> owner) =>
        " + row_number() OVER ("
        + (
            owner.Count == 0
                ? string.Empty
                : "PARTITION BY " + string.Join(", ", owner.Select(x => RenderExpr(x))) + " "
        )
        + "ORDER BY "
        + ItemOrder
        + ") - 1";

    protected virtual string RenderSelectKeptRows(SelectKeptRowsStatement kept)
    {
        var returned = kept.Returning.Select(x =>
            RenderRead("__t." + Quote(x.Column), x) ?? ("__t." + Quote(x.Column))
        );

        var predicates = kept.Key.Select(
            (col, i) =>
                KeptKeyIs(
                    kept,
                    col,
                    "__t." + Quote(col.Column),
                    RenderKeptKeyValue(kept.KeyValues[i], col)
                )
        );

        var sql = new StringBuilder();

        sql.Append("SELECT ")
            .Append(string.Join(", ", returned))
            .Append(" FROM ")
            .Append(InsertedItems(kept.Rows.Binds))
            .Append(" JOIN ")
            .Append(QualifyTable(kept.Table))
            .Append(" AS __t ON ")
            .Append(string.Join(" AND ", predicates));

        if (kept.OrderByItem)
        {
            sql.Append(" ORDER BY ").Append(ItemOrder);
        }

        return sql.ToString();
    }

    /// <summary>The condition that a column of the key of a kept row has the value of the item, both written.</summary>
    protected string KeptKeyIs(
        SelectKeptRowsStatement kept,
        ColumnExpr column,
        string stored,
        string value
    ) =>
        kept.SameNulls.Contains(column.Column)
            ? RenderSameKeyValue(stored, value, column.Type)
            : stored + " = " + value;

    /// <summary>
    /// The condition that a column and a value are one to an index whose nulls are the same (101), in the form that uses
    /// that index.
    /// </summary>
    protected abstract string RenderSameKeyValue(string column, string value, GoodbType type);

    /// <summary>Renders the value of one part of the key of <see cref="SelectKeptRowsStatement"/>, as its column holds it.</summary>
    protected virtual string RenderKeptKeyValue(SqlValue value, ColumnExpr column) =>
        RenderValue(value);

    protected virtual string RenderInsert(InsertStatement insert)
    {
        var columns = string.Join(", ", insert.Columns.Select(Quote));
        var sql = new StringBuilder();

        sql.Append("INSERT INTO ").Append(QualifyTable(insert.Table));
        AppendAlias(sql, insert.OnConflict?.Update?.RowAlias);
        // A row whose assignments are all collections with a table (048) has no column of its own.
        if (insert.Columns.Count == 0)
        {
            sql.Append(" DEFAULT VALUES");
        }
        else
        {
            sql.Append(" (").Append(columns).Append(')');

            if (insert.OverridesGeneratedKey)
            {
                sql.Append(Overriding);
            }

            if (insert.Rows is { } rows)
            {
                var (source, selected) = InsertedRows(insert, rows);

                // SQLite takes the ON of an upsert for that of a join where no WHERE stands before it.
                sql.Append(" SELECT ")
                    .Append(string.Join(", ", selected))
                    .Append(" FROM ")
                    .Append(source)
                    .Append(" WHERE true");
            }
            else
            {
                sql.Append(" VALUES (").Append(string.Join(", ", ValuesOf(insert))).Append(')');
            }
        }

        if (insert.OnConflict is { } conflict)
        {
            AppendConflict(sql, insert.Table, conflict);
        }

        AppendReturning(sql, insert.Returning);

        return sql.ToString();
    }

    /// <summary>The values that an insert writes, in the order of its columns.</summary>
    protected IReadOnlyList<string> ValuesOf(InsertStatement insert) =>
        [.. insert.Values.Select(RenderValue)];

    /// <summary>What an insert from a list (055) selects from, and what it selects, in the order of its columns.</summary>
    protected virtual (string Source, IReadOnlyList<string> Values) InsertedRows(
        InsertStatement insert,
        InsertedRows rows
    ) => (InsertedItems(rows.Binds), ValuesOf(insert));

    protected virtual void AppendConflict(
        StringBuilder sb,
        TableRef table,
        ConflictResolution conflict
    )
    {
        sb.Append(" ON CONFLICT");

        // Without a target, any unique key that conflicts leaves the row that is there.
        if (conflict.Key.Count > 0)
        {
            sb.Append(" (")
                .Append(string.Join(", ", conflict.Key.SelectMany(x => TargetParts(conflict, x))))
                .Append(')');
        }

        // A partial index is told by its condition, which the database wants as the index has it.
        if (conflict.Condition is { } condition)
        {
            sb.Append(" WHERE ").Append(IndexCondition(condition));
        }

        if (conflict.Update is not { } update)
        {
            sb.Append(" DO NOTHING");
            return;
        }

        sb.Append(" DO UPDATE SET ").Append(RenderAssignments(update.Assignments));

        if (update.Condition is { } updateCondition)
        {
            sb.Append(" WHERE ").Append(RenderExpr(updateCondition));
        }
    }

    // A column whose nulls are the same is told as the index has it.
    private IEnumerable<string> TargetParts(ConflictResolution conflict, string column) =>
        conflict.SameNulls.FirstOrDefault(x => x.Column == column) is { } same
            ? IndexKeyParts(same).Select(x => x.Sql)
            : [Quote(column)];

    protected string RenderAssignments(IReadOnlyList<SqlAssignment> assignments) =>
        string.Join(", ", assignments.Select(x => Quote(x.Column) + " = " + RenderValue(x.Value)));

    // A migration adds the rule of a period by a statement of its own (108).
    private string RenderCreateTable(CreateTableStatement createTable)
    {
        var periods = createTable
            .Indexes.Where(x => x.Period is not null)
            .SelectMany(PeriodElements);

        var elements = string.Join(", ", periods.Prepend(TableElements(createTable)));

        return $"CREATE TABLE IF NOT EXISTS {QualifyTable(createTable.Table)} ({elements})";
    }

    public string TableElements(CreateTableStatement table)
    {
        var key = table.TableConstraints?.FirstOrDefault(x =>
            x.Kind == ConstraintIrKind.PrimaryKey
        );

        var parts = table.Columns.Select(x => ColumnDefinition(x, key)).ToList();

        // Feature 012: table-level constraints (named UNIQUE / CHECK / composite PRIMARY KEY).
        // Both PostgreSQL and SQLite accept inline named constraints in CREATE TABLE, so the
        // rendering is shared; dialect-specific cases (e.g. regex) are added by overrides later.
        var constraints = (table.TableConstraints ?? [])
            .Where(x => !IsDeclaredByColumn(x, table))
            .Select(ConstraintDefinition)
            .Where(x => x.Length > 0);

        parts.AddRange(constraints);

        if (DeclaresForeignKeysInTable && table.ForeignKeys is { } foreignKeys)
        {
            parts.AddRange(foreignKeys.Select(ForeignKeyDefinition));
        }

        return string.Join(", ", parts);
    }

    public string ColumnDefinition(ColumnDef column, ConstraintDef? tableKey)
    {
        var definition = Quote(column.Name) + " " + ColumnTypeName(column);

        if (KeptExpression(column) is { } kept)
        {
            definition += " GENERATED ALWAYS AS (" + kept + ") STORED";
        }

        if (column.NotNull)
        {
            definition += " NOT NULL";
        }

        definition += column.IsGenerated
            ? RenderGenerated(column, tableKey)
            : (column.PrimaryKey ? " PRIMARY KEY" : string.Empty);

        return ColumnDefaultOf(column) is { } value ? definition + " DEFAULT " + value : definition;
    }

    /// <summary>What the database computes and keeps in the column (116), or null for a column that is written.</summary>
    public string? KeptExpression(ColumnDef column) =>
        column.Kept is { } kept ? RenderExpr(kept.Sql, numbered: false) : null;

    /// <summary>Empty for a database without policies.</summary>
    protected virtual string RenderAddPolicy(AddPolicyStatement add) => string.Empty;

    public virtual string ColumnTypeName(ColumnDef column) => TypeName(column.DslType);

    /// <summary>
    /// The default of a column, or null for none. A value of the session is one where a database has settings; the
    /// insert binds it on every other.
    /// </summary>
    public virtual string? ColumnDefaultOf(ColumnDef column) =>
        column.CallDefault is { } call ? DefaultOfCall(column, call)
        : string.IsNullOrEmpty(column.Default) ? null
        : DefaultExpression(column.Default!);

    // The call as an insert writes it (066); none in a database that has no name for the function, where a unit that
    // would call it throws.
    private string? DefaultOfCall(ColumnDef column, DatabaseCallExpr call) =>
        call.Function.NameIn(Database) is null
            ? null
            : RenderCallDefault(
                RenderValue(new ComputedValue(call) { Cast = ColumnCast.Of(column.Stored) })
            );

    /// <summary>Writes a call, already written, where it is the default of a column.</summary>
    protected virtual string RenderCallDefault(string call) => call;

    public string DefaultExpression(string literal) => RenderColumnDefault(literal);

    /// <summary>
    /// What follows the type of a column that the database fills: its own numbering, and its key when the column
    /// declares it. <paramref name="key"/> is the key that the table declares as a constraint, if it does.
    /// </summary>
    protected abstract string RenderGenerated(ColumnDef column, ConstraintDef? key);

    /// <summary>Whether a dialect writes the constraint on a column instead of on the table.</summary>
    protected virtual bool IsDeclaredByColumn(
        ConstraintDef constraint,
        CreateTableStatement table
    ) => false;

    private string RenderAddForeignKeys(AddForeignKeysStatement add)
    {
        if (DeclaresForeignKeysInTable || add.ForeignKeys.Count == 0)
        {
            return string.Empty;
        }

        var additions = add.ForeignKeys.Select(x => "ADD " + ForeignKeyDefinition(x));

        return "ALTER TABLE " + QualifyTable(add.Table) + " " + string.Join(", ", additions);
    }

    public string ForeignKeyDefinition(ForeignKeyDef foreignKey) =>
        "CONSTRAINT "
        + Quote(foreignKey.Name)
        + " "
        + KeyClauses.ForeignKey(
            foreignKey.Columns.Select(x => Quote(x.Column)),
            QualifyTable(foreignKey.References),
            foreignKey.Columns.Select(x => Quote(x.Referenced))
        )
        + DeleteRuleClause(foreignKey)
        + CheckTimeClause(foreignKey.CheckTime);

    /// <summary>What a foreign key says of when it is checked (097): nothing for the default of the databases.</summary>
    public static string CheckTimeClause(ForeignKeyCheckTime time) =>
        time == ForeignKeyCheckTime.Commit ? " DEFERRABLE INITIALLY DEFERRED" : string.Empty;

    protected virtual string DeleteRuleClause(ForeignKeyDef foreignKey) =>
        foreignKey.DeleteRule switch
        {
            ForeignKeyDeleteRule.Delete => " ON DELETE CASCADE",
            ForeignKeyDeleteRule.Null when foreignKey.SetNullColumns.Count > 0 =>
                throw new System.NotSupportedException(
                    $"{Database} does not support column-scoped ON DELETE SET NULL (...)."
                ),
            ForeignKeyDeleteRule.Null => " ON DELETE SET NULL",
            ForeignKeyDeleteRule.Restrict => " ON DELETE RESTRICT",
            _ => string.Empty,
        };

    /// <summary>Empty for a constraint of another database (061), and for what this one does not hold.</summary>
    public string ConstraintDefinition(ConstraintDef constraint)
    {
        if (!constraint.IsIn(Database))
        {
            return string.Empty;
        }

        var name = "CONSTRAINT " + Quote(constraint.Name) + " ";

        switch (constraint.Kind)
        {
            case ConstraintIrKind.PrimaryKey:
                return name + KeyClauses.PrimaryKey(constraint.Columns.Select(Quote));
            case ConstraintIrKind.Unique:
                return name + KeyClauses.Unique(constraint.Columns.Select(Quote));
            case ConstraintIrKind.Check:
            case ConstraintIrKind.Regex:
                var condition = CheckCondition(constraint);

                return condition.Length == 0 ? string.Empty : name + "CHECK (" + condition + ")";
            default:
                return string.Empty;
        }
    }

    /// <summary>The name an index has in this database.</summary>
    public virtual string IndexName(TableRef table, IndexDef index) => index.Name;

    /// <summary>The condition of an index, as the statement that creates it writes it (063).</summary>
    public string IndexCondition(CheckCondition condition) =>
        condition switch
        {
            ExpressionCondition x => CheckSqlWriter.Write(x.Expression, CheckDialect(x.Expression)),
            SqlCondition x => "(" + x.Sql.Value + ")",
            _ => throw new System.InvalidOperationException(
                "The condition of an index is an expression or SQL."
            ),
        };

    /// <summary>What an index holds of a row in one place of its key: a column, or the result of a call (101).</summary>
    public string IndexKey(IndexColumn key) =>
        key.Expression is { } expression
            ? CollatedKey(RenderExpr(expression.Sql, numbered: false), key.IsDecimal)
            : Quote(key.Column!);

    /// <summary>What is computed for a place of a key, with what a comparison of it says in a statement.</summary>
    protected virtual string CollatedKey(string sql, bool isDecimal) => sql;

    /// <summary>
    /// The same where anything stands beside it. A column and a call do so by themselves; what else is computed has
    /// parentheses, without which the last of its operators would take what follows, and which the grammar of a key asks for.
    /// </summary>
    public string KeyInStatement(IndexColumn key) =>
        key.Expression?.Sql is null or DatabaseCallExpr or TextFunctionExpr
            ? IndexKey(key)
            : "(" + IndexKey(key) + ")";

    /// <summary>The places that it takes in the key of an index of this database.</summary>
    public virtual IReadOnlyList<IndexKeyPart> IndexKeyParts(IndexColumn key) =>
        [
            new IndexKeyPart(KeyInStatement(key), key.Column, key.Descending)
            {
                Shown = key.Expression?.Written ?? key.Column!,
            },
        ];

    /// <summary>
    /// The rule of a period as an element of the <c>CREATE TABLE</c> of generated code (108). Default: none, for a database
    /// that has no such rule.
    /// </summary>
    protected virtual IEnumerable<string> PeriodElements(IndexDef index) => [];

    /// <summary>What stands after the key of an index whose nulls are the same. Default: nothing.</summary>
    protected virtual string SameNullsClause => string.Empty;

    /// <summary>Whether an index says in words that its nulls are the same, and not by its key.</summary>
    public bool SaysSameNulls => SameNullsClause.Length > 0;

    /// <summary>Empty for a database that the index is not for.</summary>
    protected virtual string RenderCreateIndex(CreateIndexStatement create)
    {
        var index = create.Index;

        var columns = string.Join(
            ", ",
            index
                .Columns.SelectMany(IndexKeyParts)
                .Select(x => x.Sql + (x.Descending ? " DESC" : string.Empty))
        );

        var included =
            index.Include.Count == 0
                ? string.Empty
                : " INCLUDE (" + string.Join(", ", index.Include.Select(Quote)) + ")";

        var condition = index.Condition is { } where
            ? " WHERE " + IndexCondition(where)
            : string.Empty;

        return (index.IsUnique ? "CREATE UNIQUE INDEX " : "CREATE INDEX ")
            + (create.IfNotExists ? "IF NOT EXISTS " : string.Empty)
            + Quote(IndexName(create.Table, index))
            + " ON "
            + QualifyTable(create.Table)
            + (index.Method is { } method ? " USING " + method.Value : string.Empty)
            + " ("
            + columns
            + ")"
            + included
            + (index.AreNullsSame ? SameNullsClause : string.Empty)
            + condition;
    }

    public string CheckCondition(ConstraintDef constraint) =>
        constraint.Condition switch
        {
            PatternCondition x => RenderPattern(constraint.Columns[0], x),
            ExpressionCondition x => CheckSqlWriter.Write(x.Expression, CheckDialect(x.Expression)),
            SqlCondition x => x.Sql,
            { } x => BoundCheckSqlWriter.Write(x, CheckDialect(null)),
            null => throw new System.InvalidOperationException(
                $"Constraint '{constraint.Name}' holds no condition."
            ),
        };

    /// <summary>How the checks of this dialect are written; <paramref name="expression"/> is that of a
    /// <c>@check</c>, and <see langword="null"/> for a check of another annotation.</summary>
    protected abstract ICheckSqlDialect CheckDialect(SqlExpr? expression);

    /// <summary>
    /// The condition of a regular expression over a column. Default: empty, no database-level enforcement, for a
    /// dialect without a regular expression operator (SQLite).
    /// </summary>
    protected virtual string RenderPattern(string column, PatternCondition pattern) => string.Empty;

    private string RenderFixedSelect(SelectBlock block)
    {
        var composer = new SqlComposer();
        ComposeResult(composer, block, numbered: true);

        return composer.FixedText();
    }

    /// <summary>
    /// Whether this dialect renders <paramref name="node"/> as a nested SQL subquery so any group aggregate inside it
    /// must be hoisted out to the enclosing <c>GROUP BY</c> block first (087).
    /// </summary>
    protected virtual bool WrapsAggregateInSubquery(SqlExpr node) => false;

    /// <summary>
    /// Whether this dialect writes the value of <paramref name="average"/> in a sum and in a count, so that what runs a
    /// query or calls a function there is named before it is read (#384).
    /// </summary>
    protected abstract bool WritesAveragedValueTwice(AggregateExpr average);

    /// <summary>Puts a block in the form the dialect writes it in.</summary>
    protected virtual SelectBlock Lower(SelectBlock block) =>
        AveragedValue.SelectFirst(
            GroupedBlockSealer.SealForDialect(block, WrapsAggregateInSubquery),
            WritesAveragedValueTwice
        );

    /// <summary>Puts what a whole statement computes once (107) in the form the dialect writes it in.</summary>
    protected virtual SelectBlock LowerHeld(SelectBlock block) => block;

    /// <summary>
    /// What reads the value of <paramref name="expression"/>, already written, where it leaves the statement; null
    /// where it leaves as it is.
    /// </summary>
    protected virtual string? RenderRead(string sql, SqlExpr expression) => null;

    // The block whose rows the statement returns.
    private void ComposeResult(SqlComposer composer, SelectBlock written, bool numbered)
    {
        var block = LowerHeld(written);
        ComposeHeld(composer, block.Held, numbered);

        if (!block.Distinct || !block.Items.Any(IsConvertedOnRead))
        {
            ComposeBlock(
                composer,
                block,
                numbered,
                isResult: true,
                followsHeld: block.Held.Count > 0
            );

            return;
        }

        // Rows are told apart and ordered as the columns are, so they are read from around the block that does so.
        var names = Enumerable.Range(0, block.Items.Count).Select(ResultName).ToList();

        var read = block.Items.Select(
            (x, i) =>
                x is ExpressionItem item && RenderRead(Quote(names[i]), item.Expr) is { } converted
                    ? converted
                    : Quote(names[i])
        );

        composer.Append(
            (block.Held.Count > 0 ? " " : string.Empty)
                + "SELECT "
                + string.Join(", ", read)
                + " FROM ("
        );

        ComposeBlock(
            composer,
            block with
            {
                Items =
                [
                    .. block.Items.Select(
                        (x, i) => x is ExpressionItem item ? item with { Alias = names[i] } : x
                    ),
                ],
            },
            numbered
        );

        composer.Append(") AS \"__result\"");
    }

    private void ComposeHeld(SqlComposer composer, EquatableArray<HeldBlock> held, bool numbered)
    {
        for (var i = 0; i < held.Count; i++)
        {
            composer.Append((i == 0 ? "WITH " : ", ") + Quote(held[i].Name) + " AS MATERIALIZED (");
            ComposeBlock(composer, held[i].Block, numbered);
            composer.Append(")");
        }
    }

    private bool IsConvertedOnRead(SqlSelectItem item) =>
        item is ExpressionItem x && RenderRead(string.Empty, x.Expr) is not null;

    private static string ResultName(int index) =>
        "__r" + index.ToString(CultureInfo.InvariantCulture);

    // Every SELECT of a statement is written here, down to the one a FROM reads.
    private void ComposeBlock(
        SqlComposer composer,
        SelectBlock written,
        bool numbered,
        bool isResult = false,
        bool followsHeld = false
    )
    {
        var block = Lower(InstantRanges.Added(written, _around));

        Within(block.From, block.Joins)
            .ComposeLowered(composer, block, numbered, isResult, followsHeld);
    }

    private SqlDialectRendererBase Within(RowSource? from, IReadOnlyList<SqlJoinClause> joins)
    {
        var inner = (SqlDialectRendererBase)MemberwiseClone();
        inner._around = InstantRanges.RowAliases(_around, from, joins);

        return inner;
    }

    // The joins, the condition and the order of a collection read its own rows.
    private SqlDialectRendererBase WithinRowsOf(CollectionItem collection) =>
        Within(collection.Rows.From, collection.Rows.Joins);

    private void ComposeLowered(
        SqlComposer composer,
        SelectBlock block,
        bool numbered,
        bool isResult,
        bool followsHeld
    )
    {
        if (followsHeld)
        {
            composer.Append(block.From is BlockSource { IsMaterialized: true } ? ", " : " ");
        }

        if (block.From is BlockSource { IsMaterialized: true } materialized)
        {
            composer.Append(
                (followsHeld ? string.Empty : "WITH ")
                    + Quote(StepName(block))
                    + " AS MATERIALIZED ("
            );

            ComposeBlock(composer, materialized.Block, numbered);
            composer.Append(") ");
        }

        if (block.From is CombinedSource { IsWholeResult: true } whole && OnlyReads(block))
        {
            ComposeUnion(composer, whole.Blocks, ResultColumns(block, whole, isResult), numbered);

            return;
        }

        var items = block.Items.SelectMany(
            (x, i) =>
                isResult && x is ExpressionItem item && ReadItem(item, numbered) is { } read
                    ? [read + " AS " + Quote(ResultName(i))]
                    : RenderSelectItem(x, block.Distinct, numbered)
        );

        AppendSpliced(
            composer,
            (block.Distinct ? "SELECT DISTINCT " : "SELECT ") + string.Join(", ", items),
            default
        );

        ComposeSource(composer, block, numbered);

        var joins = new StringBuilder();
        AppendJoins(joins, block.Joins, numbered);

        foreach (var collection in block.Items.OfType<CollectionItem>())
        {
            WithinRowsOf(collection).AppendCollections(joins, [collection], numbered);
        }

        AppendSpliced(composer, joins.ToString(), default);

        ComposeWhere(composer, block.Where, numbered);

        AppendSpliced(composer, GroupByClause(block.GroupBy, numbered), default);

        ComposeHaving(composer, block.Having, numbered);

        AppendSpliced(
            composer,
            OrderByClause(block.OrderBy, numbered, block.Distinct ? block.Items : []),
            default
        );

        ComposePage(composer, block.Take, block.Skip, numbered);

        // Where the database locks no row, a unit that asks for a lock is refused before it sends anything, and the
        // one writer that it lets in needs none for what a mutation locks by itself (048).
        if (LocksRows)
        {
            foreach (var rowLock in block.Locks)
            {
                composer.Append(RenderRowLock(rowLock));
            }
        }
    }

    /// <summary>
    /// The rows of the lists that are bound to <paramref name="placeholders"/>, one for each item: the source of the rows,
    /// the expression of each value and that of the place of the item, from zero.
    /// </summary>
    protected abstract (string Source, IReadOnlyList<string> Values, string Ordinal) ItemRows(
        IReadOnlyList<int> placeholders
    );

    /// <summary>
    /// The rows that an insert from a list (055) selects from, whose columns are <see cref="ItemName"/> and
    /// <see cref="ItemOrder"/>.
    /// </summary>
    protected virtual string InsertedItems(IReadOnlyList<int> placeholders) =>
        ItemRows(placeholders).Source;

    /// <summary>The value of one column, as <see cref="InsertedItems"/> names it.</summary>
    protected static string ItemName(int column) => $"__items.c{column}";

    private string RenderInsertItems(InsertItemsStatement insert)
    {
        var owner = OwnerValues(insert.OwnerTypes);
        var (source, items, ordinal) = ItemRows([
            .. Enumerable.Range(owner.Count + 1, insert.ItemColumns.Count),
        ]);
        var values = ItemValues(items, insert.ItemTypes);
        var columns = insert.OwnerColumns.ToList();
        var selected = new List<string>(owner);

        if (insert.Position is { } position)
        {
            columns.Add(position.Column);
            selected.Add(PositionOf(insert, position, ordinal));
        }

        columns.AddRange(insert.ItemColumns);
        selected.AddRange(values);

        return "INSERT INTO "
            + QualifyTable(insert.Table)
            + " ("
            + string.Join(", ", columns.Select(Quote))
            + ") SELECT "
            + string.Join(", ", selected)
            + " FROM "
            + source
            // SQLite takes the ON of an upsert for that of a join where no WHERE stands before it.
            + " WHERE true"
            + ItemConflictClause(insert);
    }

    // The columns are written with their table: a list of items has columns of its own.
    private string RenderDeleteItems(DeleteItemsStatement delete)
    {
        var ownerValues = OwnerValues(delete.OwnerTypes);
        var owner = delete.OwnerColumns.Select((x, i) => Quote(x) + " = " + ownerValues[i]);
        var (source, items, _) = ItemRows([
            .. Enumerable.Range(delete.OwnerColumns.Count + 1, delete.ItemColumns.Count),
        ]);
        var values = ItemValues(items, delete.ItemTypes);
        var table = QualifyTable(delete.Table);

        var same = delete.ItemColumns.Select(
            (x, i) =>
            {
                var column = table + "." + Quote(x);

                return $"({column} = {values[i]} OR ({column} IS NULL AND {values[i]} IS NULL))";
            }
        );

        return "DELETE FROM "
            + table
            + " WHERE "
            + string.Join(" AND ", owner)
            + " AND EXISTS (SELECT 1 FROM "
            + source
            + " WHERE "
            + string.Join(" AND ", same)
            + ")";
    }

    private IReadOnlyList<string> ItemValues(
        IReadOnlyList<string> values,
        EquatableArray<StoredType> types
    ) => [.. values.Select((x, i) => ItemValue(x, types[i]))];

    /// <summary>A value of a list of items, as its column takes it.</summary>
    // A list of JSON is bound as a list of text, as one JSON value is bound as text.
    protected virtual string ItemValue(string value, StoredType type) =>
        value + ParameterCast(type.Value.Name);

    // The parts of the key of the owner, as its columns take them.
    private IReadOnlyList<string> OwnerValues(EquatableArray<StoredType> types) =>
        [.. types.Select((x, i) => OwnerValue(Placeholder(i + 1), x))];

    /// <summary>A part of the key of the owner, as its column takes it.</summary>
    protected virtual string OwnerValue(string placeholder, StoredType type) => placeholder;

    private string PositionOf(InsertItemsStatement insert, ItemPosition position, string ordinal)
    {
        if (!position.Appends)
        {
            return ordinal;
        }

        var owner = OwnerValues(insert.OwnerTypes);
        var ofOwner = insert.OwnerColumns.Select((x, i) => Quote(x) + " = " + owner[i]);

        return "(SELECT COALESCE(max("
            + Quote(position.Column)
            + "), -1) + 1 FROM "
            + QualifyTable(insert.Table)
            + " WHERE "
            + string.Join(" AND ", ofOwner)
            + ") + "
            + ordinal;
    }

    private string ItemConflictClause(InsertItemsStatement insert)
    {
        if (insert.OnConflict == ItemConflict.None)
        {
            return string.Empty;
        }

        var clause = " ON CONFLICT (" + string.Join(", ", insert.Key.Select(Quote)) + ")";
        var replaced = insert.ItemColumns.Where(x => !insert.Key.Contains(x)).ToList();

        return insert.OnConflict == ItemConflict.Skip || replaced.Count == 0
            ? clause + " DO NOTHING"
            : clause
                + " DO UPDATE SET "
                + string.Join(", ", replaced.Select(x => Quote(x) + " = excluded." + Quote(x)));
    }

    /// <summary>What locks the rows of a block (059), in a dialect that <see cref="LocksRows"/>.</summary>
    protected virtual string RenderRowLock(SqlRowLock rowLock) =>
        throw new System.NotSupportedException($"{Database.Value} renders no row lock.");

    // A name of its own for each step of one chain. A step that is made inside one as that is written (#384) may have
    // the same: it stands in the step that reads it, where the name means the inner one.
    private static string StepName(SelectBlock block)
    {
        var depth = 0;

        for (var i = block; i.From is BlockSource source; i = source.Block)
        {
            depth++;
        }

        return "__step" + depth.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Whether a block over <see cref="SingleRowSource"/> needs an explicit single-row <c>FROM</c> clause.</summary>
    protected virtual bool NeedsSingleRowFrom(SelectBlock block) => block.Joins.Count > 0;

    private void ComposeSource(SqlComposer composer, SelectBlock block, bool numbered)
    {
        if (block.From is SingleRowSource)
        {
            if (NeedsSingleRowFrom(block))
            {
                composer.Append(" FROM (SELECT 1) AS " + Quote(SingleRowSource.AliasName));
            }

            return;
        }

        if (block.From is BlockSource { IsMaterialized: true } step)
        {
            composer.Append(" FROM " + Quote(StepName(block)) + " " + Quote(step.Name));
            return;
        }

        if (block.From is CombinedSource combined)
        {
            ComposeCombined(composer, combined, numbered);

            return;
        }

        if (block.From is not BlockSource derived)
        {
            composer.Append(" FROM " + RenderNamedSource(block.From));
            return;
        }

        composer.Append(" FROM (");
        ComposeBlock(composer, derived.Block, numbered);
        composer.Append(") " + Quote(derived.Name));
    }

    // SQLite takes no order, page or step inside a UNION ALL, so a block that has one is a table of its own there. So is
    // one of distinct rows, whose keys PostgreSQL takes only as they are selected: they are converted around it.
    private void ComposeCombined(SqlComposer composer, CombinedSource combined, bool numbered)
    {
        composer.Append(" FROM (");
        ComposeUnion(composer, combined.Blocks, combined.Columns, numbered);
        composer.Append(") " + Quote(combined.Name));
    }

    private void ComposeUnion(
        SqlComposer composer,
        EquatableArray<SelectBlock> blocks,
        EquatableArray<CombinedColumn> columns,
        bool numbered
    )
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i > 0)
            {
                composer.Append(" UNION ALL ");
            }

            var block = blocks[i];

            if (!IsTableOfItsOwn(block))
            {
                ComposeBlock(composer, Converting(block, columns), numbered);

                continue;
            }

            var read = block.Items.Cast<ExpressionItem>().Zip(columns, Reread);

            composer.Append("SELECT " + string.Join(", ", read) + " FROM (");
            ComposeBlock(composer, block, numbered);
            composer.Append(") " + Quote(CombinedRowsName));
        }
    }

    // Whether the block has no clause of its own, which would be lost where the block is left out.
    private static bool OnlyReads(SelectBlock block) =>
        block is { Take: null, Skip: null, Distinct: false }
        && block is { Joins.Count: 0, Where.Count: 0, GroupBy.Count: 0, Having.Count: 0 }
        && block is { OrderBy.Count: 0, Locks.Count: 0 };

    // What leaves the statement as another type than it is kept as leaves each query so, as no block around them reads it.
    private EquatableArray<CombinedColumn> ResultColumns(
        SelectBlock block,
        CombinedSource rows,
        bool isResult
    ) =>
        !isResult
            ? rows.Columns
            :
            [
                .. block.Items.Zip(
                    rows.Columns,
                    (item, column) =>
                        IsConvertedOnRead(item)
                            ? column with
                            {
                                Stored = StoredType.Plain(column.Stored.Value),
                            }
                            : column
                ),
            ];

    private bool IsTableOfItsOwn(SelectBlock block) =>
        block.Distinct
        || block.OrderBy.Count > 0
        || block.Take is not null
        || block.Skip is not null
        || Lower(block).From is BlockSource { IsMaterialized: true };

    private static SelectBlock Converting(
        SelectBlock block,
        EquatableArray<CombinedColumn> columns
    ) =>
        block with
        {
            Items =
            [
                .. block
                    .Items.Cast<ExpressionItem>()
                    .Zip(columns, (item, column) => item with { Converted = column.Stored }),
            ],
        };

    private string Reread(ExpressionItem item, CombinedColumn column)
    {
        var name = Quote(column.Name);

        var read = new ColumnExpr(
            null,
            column.Name,
            StoredColumn.TypeOf(item.Expr, item.ValueType!.Value)
        );

        var converted =
            item.Expr is NullExpr
                ? RenderConverted(name, item.Expr, read.Type, column.Stored)
                : RenderConverted(name, read, read.Type, column.Stored);

        return converted == name ? name : converted + " AS " + name;
    }

    /// <summary>
    /// Writes a value of <paramref name="from"/> as one of a column of <see cref="CombinedSource"/>, where the values of
    /// other blocks are too.
    /// </summary>
    protected virtual string RenderConverted(
        string sql,
        SqlExpr expression,
        GoodbType from,
        StoredType to
    ) => from == to.Value ? sql : RenderCast(sql, from, to.Value);

    /// <summary>A block that is part of an expression or of a select item, splicing conditional pieces when composing.</summary>
    protected string RenderBlock(SelectBlock block, bool numbered)
    {
        var composer = new SqlComposer();
        ComposeBlock(composer, block, numbered);

        if (_spliced is not null && composer.HasConditionals)
        {
            return Splice(composer.Fragments());
        }

        return composer.FixedText();
    }

    /// <summary>Writes the <c>WHERE</c> of the rows of a collection, splicing conditional pieces when composing.</summary>
    // The renderer is the one of the rows already: 'WithinRowsOf'.
    protected string RenderWhere(SelectBlock rows, bool numbered)
    {
        var where = InstantRanges.Added(rows, _around).Where;

        if (where.Count == 0)
        {
            return string.Empty;
        }

        if (_spliced is null)
        {
            var sb = new StringBuilder();
            AppendWhere(sb, where, numbered);
            return sb.ToString();
        }

        var composer = new SqlComposer();
        ComposeWhere(composer, where, numbered);

        return composer.HasConditionals ? Splice(composer.Fragments()) : composer.FixedText();
    }

    private string Splice(IReadOnlyList<SqlFragment> fragments)
    {
        var index = _spliced!.Count;
        _spliced.Add(fragments);

        return SpliceMarker + index.ToString(CultureInfo.InvariantCulture) + SpliceMarker;
    }

    // A value that is NULL where one of 'guards' is missing. It may hold pieces of its own, which leave with it.
    private string SpliceOrNull(string value, EquatableArray<string> guards)
    {
        if (value.IndexOf(SpliceMarker) < 0)
        {
            return Splice([new SqlFragment(value, [.. guards], Otherwise: "NULL")]);
        }

        var composer = new SqlComposer();
        AppendSpliced(composer, value, guards);
        composer.Append(new SqlFragment(string.Empty, [.. guards], Otherwise: "NULL"));

        return Splice(composer.Fragments());
    }

    // Expands splice markers left by conditional sub-blocks into fragments of the surrounding composer.
    private void AppendSpliced(
        SqlComposer composer,
        string text,
        EquatableArray<string> outerGuards,
        bool conditionKeyword = false,
        bool startsConditions = false,
        bool inConditionalWhere = false,
        ConditionClause clause = ConditionClause.Where
    )
    {
        if (text.Length == 0)
        {
            return;
        }

        if (_spliced is null || text.IndexOf(SpliceMarker) < 0)
        {
            AppendPlainPart(
                composer,
                text,
                outerGuards,
                conditionKeyword,
                startsConditions,
                clause
            );

            return;
        }

        var needsKeyword = conditionKeyword;
        var needsStart = startsConditions;
        var position = 0;

        while (position < text.Length)
        {
            var open = text.IndexOf(SpliceMarker, position);

            if (open < 0)
            {
                AppendPlainPart(
                    composer,
                    text.Substring(position),
                    outerGuards,
                    needsKeyword,
                    needsStart,
                    clause
                );

                break;
            }

            var close = text.IndexOf(SpliceMarker, open + 1);

            if (
                close < 0
                || !int.TryParse(
                    text.Substring(open + 1, close - open - 1),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var innerIndex
                )
                || innerIndex >= _spliced.Count
            )
            {
                (needsKeyword, needsStart) = AppendPlainAndAdvance(
                    composer,
                    text.Substring(position, open - position + 1),
                    outerGuards,
                    needsKeyword,
                    needsStart,
                    clause
                );

                position = open + 1;
                continue;
            }

            if (open > position)
            {
                (needsKeyword, needsStart) = AppendPlainAndAdvance(
                    composer,
                    text.Substring(position, open - position),
                    outerGuards,
                    needsKeyword,
                    needsStart,
                    clause
                );
            }

            (needsKeyword, needsStart) = AppendSplicedGroup(
                composer,
                _spliced[innerIndex],
                outerGuards,
                inConditionalWhere,
                needsKeyword,
                needsStart,
                clause
            );

            position = close + 1;
        }
    }

    private void ComposePage(SqlComposer composer, SqlLimit? take, SqlLimit? skip, bool numbered)
    {
        // What stands for the omitted 'take' of a statement that skips rows.
        var unbounded = skip is null ? string.Empty : UnboundedLimit;

        if (take is null)
        {
            if (skip is not null)
            {
                Append(composer, unbounded + " OFFSET " + Value(skip, numbered), skip.Guards);
            }

            return;
        }

        var limit = " LIMIT " + Value(take, numbered);

        if (take.Guards.Count == 0)
        {
            composer.Append(limit);
        }
        else
        {
            composer.Append(new SqlFragment(limit, take.Guards, unbounded));
        }

        if (skip is not null)
        {
            Append(composer, " OFFSET " + Value(skip, numbered), skip.Guards);
        }
    }

    private static void Append(SqlComposer composer, string text, IReadOnlyList<string> guards)
    {
        if (guards.Count == 0)
        {
            composer.Append(text);
        }
        else
        {
            composer.Append(new SqlFragment(text, guards));
        }
    }

    private string Value(SqlLimit limit, bool numbered)
    {
        if (!limit.IsParameter)
        {
            return limit.Literal.ToString(CultureInfo.InvariantCulture);
        }

        return numbered ? Bound(limit.ParameterIndex) : Marked(limit.ParameterIndex);
    }

    private void ComposeWhere(SqlComposer composer, EquatableArray<SqlExpr> where, bool numbered) =>
        ComposeConditions(composer, where, numbered, ConditionClause.Where);

    private void ComposeHaving(
        SqlComposer composer,
        EquatableArray<SqlExpr> having,
        bool numbered
    ) => ComposeConditions(composer, having, numbered, ConditionClause.Having);

    // The filter of an aggregate, which is not written where none of its conditions is on. The conditions that are always
    // there are written as they were read.
    private string FilterClause(SqlExpr? filter, bool numbered)
    {
        if (filter is null)
        {
            return string.Empty;
        }

        var conditions = Conjuncts(filter).ToList();
        var isAlwaysThere = conditions.Any(IsAlwaysThere);
        var omissible = conditions.SelectMany(Omissible).Select(x => x.Guards).ToList();

        if (_spliced is null || omissible.Count == 0)
        {
            return " FILTER (WHERE " + RenderCondition(filter, numbered) + ")";
        }

        var composer = new SqlComposer();
        ComposeConditions(composer, [.. conditions], numbered, ConditionClause.Filter);

        composer.Append(SqlFragment.OfClauses(")", [.. omissible], least: isAlwaysThere ? 0 : 1));

        return Splice(composer.Fragments());
    }

    // The rows of the aggregate whose value is NULL, which 'count(DISTINCT …)' passes over.
    private string NullFilterClause(AggregateExpr aggregate, bool numbered)
    {
        var value = RenderExpr(aggregate.Value!, numbered);
        var isOfNull = new IsNullExpr(new GroupExpr(aggregate.Value!), Negated: false);

        return aggregate.Filter is null ? " FILTER (WHERE (" + value + ") IS NULL)"
            : Conjuncts(aggregate.Filter).Any(x => Omissible(x).Any())
                ? FilterClause(
                    new LogicalExpr(LogicalOperator.And, isOfNull, aggregate.Filter),
                    numbered
                )
            : " FILTER (WHERE ("
                + RenderCondition(aggregate.Filter, numbered)
                + ") AND ("
                + value
                + ") IS NULL)";
    }

    protected static IEnumerable<SqlExpr> Conjuncts(SqlExpr condition) =>
        condition is LogicalExpr { Operator: LogicalOperator.And } both
            ? Conjuncts(both.Left).Concat(Conjuncts(both.Right))
            : [condition];

    // Unconditional conditions come first, so that what follows them knows its keyword.
    private void ComposeConditions(
        SqlComposer composer,
        EquatableArray<SqlExpr> conditions,
        bool numbered,
        ConditionClause clause
    )
    {
        var always = conditions.Where(IsAlwaysThere).ToList();

        if (always.Count > 0)
        {
            var rendered = always.Select(x => RenderConjunct(x, conditions.Count, numbered));

            AppendSpliced(
                composer,
                ConditionKeywords.Opening(clause) + string.Join(" AND ", rendered),
                default
            );
        }

        var isFirst = true;

        foreach (var omissible in conditions.Where(x => !IsAlwaysThere(x)))
        {
            if (omissible is AnyOfExpr any)
            {
                composer.Append(
                    SqlFragment.OfClauses(
                        always.Count > 0 ? " AND " : string.Empty,
                        [.. any.Omissible.Select(x => x.Guards)],
                        least: 1
                    ) with
                    {
                        ConditionKeyword = always.Count == 0,
                        StartsConditions = always.Count == 0 && isFirst,
                        Clause = clause,
                    }
                );

                ComposeAnyOf(composer, any, numbered, inConditionalWhere: always.Count == 0);
                isFirst = false;

                continue;
            }

            var conditional = (ConditionalExpr)omissible;
            var condition = RenderConjunct(conditional.Condition, conditions.Count, numbered);

            if (always.Count > 0)
            {
                AppendSpliced(composer, " AND " + condition, conditional.Guards);
            }
            else
            {
                AppendSpliced(
                    composer,
                    condition,
                    conditional.Guards,
                    conditionKeyword: true,
                    startsConditions: isFirst,
                    inConditionalWhere: true,
                    clause: clause
                );
            }

            isFirst = false;
        }
    }

    // The conditions of which one is enough. The parentheses are there with two of them, and ' OR ' with one before it, so that
    // one alone stands as if it had been written so.
    private void ComposeAnyOf(
        SqlComposer composer,
        AnyOfExpr any,
        bool numbered,
        bool inConditionalWhere
    )
    {
        var always = any
            .Always.Select(x => RenderConjunct(x, any.Conditions.Count, numbered))
            .ToList();

        var guards = any.Omissible.Select(x => (IReadOnlyList<string>)x.Guards).ToList();

        composer.Append(SqlFragment.OfClauses("(", guards, least: 2 - always.Count));

        AppendSpliced(
            composer,
            string.Join(" OR ", always),
            default,
            inConditionalWhere: inConditionalWhere
        );

        var before = 0;

        foreach (var conditional in any.Omissible)
        {
            if (always.Count > 0 || before > 0)
            {
                var separator = SqlFragment.OfClauses(
                    " OR ",
                    [.. guards.Take(before)],
                    least: 1 - always.Count
                );

                composer.Append(
                    separator with
                    {
                        Guards = SqlFragment.MergeGuards(conditional.Guards, separator.Guards),
                    }
                );
            }

            AppendSpliced(
                composer,
                RenderConjunct(conditional.Condition, any.Conditions.Count, numbered),
                conditional.Guards,
                inConditionalWhere: inConditionalWhere
            );

            before++;
        }

        composer.Append(SqlFragment.OfClauses(")", guards, least: 2 - always.Count));
    }

    // One that is there whatever the parameters are, as one of several is where another of them always is.
    private static bool IsAlwaysThere(SqlExpr condition) =>
        condition switch
        {
            ConditionalExpr => false,
            AnyOfExpr any => any.Always.Any(),
            _ => true,
        };

    private static IEnumerable<ConditionalExpr> Omissible(SqlExpr condition) =>
        condition switch
        {
            ConditionalExpr conditional => [conditional],
            AnyOfExpr any => any.Omissible,
            _ => [],
        };

    private string GroupByClause(EquatableArray<SqlGroupExpr> terms, bool numbered) =>
        terms.Count == 0 ? string.Empty : " GROUP BY " + Keys(terms, numbered);

    private string Keys(EquatableArray<SqlGroupExpr> terms, bool numbered) =>
        string.Join(", ", terms.Select(x => RenderOperand(RenderKey(x.Expr, numbered), x.Type)));

    private string PartitionClause(EquatableArray<SqlGroupExpr> terms, bool numbered) =>
        terms.Count == 0 ? string.Empty : "PARTITION BY " + Keys(terms, numbered) + " ";

    protected string OrderByClause(IReadOnlyList<SqlOrderExpr> terms, bool numbered) =>
        OrderByClause(terms, numbered, selected: []);

    private string OrderByClause(
        IReadOnlyList<SqlOrderExpr> terms,
        bool numbered,
        EquatableArray<SqlSelectItem> selected
    ) =>
        terms.Count == 0
            ? string.Empty
            : " ORDER BY "
                + string.Join(", ", terms.Select(x => RenderOrderTerm(x, numbered, selected)));

    private string RenderOrderTerm(
        SqlOrderExpr term,
        bool numbered,
        EquatableArray<SqlSelectItem> selected
    ) =>
        RenderOperand(PlaceOf(term.Expr, selected) ?? RenderKey(term.Expr, numbered), term.Type)
        + (term.Descending ? " DESC" : " ASC")
        + (term.CanBeNull ? NullPlacement(term.Descending) : string.Empty);

    // PostgreSQL has to find a key of distinct rows among what they select. Written again, a computed one would have
    // other numbers for its parameters where the text is composed at run time.
    private static string? PlaceOf(SqlExpr key, EquatableArray<SqlSelectItem> selected)
    {
        if (key is ColumnExpr)
        {
            return null;
        }

        var index = selected.ToList().FindIndex(x => x is ExpressionItem item && item.Expr == key);

        return index < 0 ? null : (index + 1).ToString(CultureInfo.InvariantCulture);
    }

    // 'in []' is written as TRUE or FALSE, and PostgreSQL takes no bare constant as a key, in parentheses or not.
    private string RenderKey(SqlExpr key, bool numbered) =>
        key switch
        {
            GroupExpr group => RenderKey(group.Inner, numbered),
            InExpr { Items.Count: 0 } x => x.Negated ? "(1 = 1)" : "(1 = 0)",
            _ => RenderExpr(key, numbered),
        };

    /// <summary>Adds what the selected collections need in the FROM clause, if the dialect fetches them there.</summary>
    protected virtual void AppendCollections(
        StringBuilder sb,
        IReadOnlyList<SqlSelectItem> items,
        bool numbered
    )
    {
        // A dialect that fetches collections in the select list needs nothing here.
    }

    /// <summary>
    /// The block that reads the elements of a collection, and how they are aggregated from it. It is needed where the
    /// elements have an order that leaves some of them equal, a page or are told apart, and where a value is not a column of their own rows: SQL
    /// takes an aggregate of nothing but outer columns for one of the outer statement.
    /// </summary>
    protected static (SelectBlock Rows, IReadOnlyList<SqlOrderExpr> Order)? ElementRows(
        CollectionItem collection
    )
    {
        var block = collection.Rows;
        var own = new HashSet<string>(BlockSealer.Defines(block));

        var isPlain =
            block is { Take: null, Skip: null, Distinct: false }
            && block.GroupBy.Count == 0
            && (block.OrderBy.Count == 0 || block.IsOrderTotal)
            && block.From is TableSource or HeldSource or PackedSource
            && block.Joins.All(x => x is SqlJoin)
            && collection.Columns.All(x =>
                x is ColumnExpr { Alias: { } alias } && own.Contains(alias)
            );

        if (isPlain)
        {
            return null;
        }

        var items = block
            .Items.Cast<ExpressionItem>()
            .Select((x, i) => x with { Alias = ElementName(i) })
            .ToList();

        var order = new List<SqlOrderExpr>();

        if (block.Distinct)
        {
            // Every column makes the order one of the rows, which are all different.
            var ordered = new HashSet<int>();

            foreach (var term in block.OrderBy)
            {
                var index = items.FindIndex(x => Equals(x.Expr, term.Expr));

                if (index >= 0 && ordered.Add(index))
                {
                    order.Add(term with { Expr = ElementColumn(index, term.Type) });
                }
            }

            // Whether the others can be null is not known here, and saying that they can puts a null in one place in
            // every dialect.
            order.AddRange(
                Enumerable
                    .Range(0, items.Count)
                    .Where(x => !ordered.Contains(x))
                    .Select(x => ElementOrder(x, items[x].ValueType ?? GoodbType.String))
            );
        }
        else if (block.OrderBy.Count > 0)
        {
            items.Add(new ExpressionItem(new RowNumberExpr(block.OrderBy), PositionColumn));

            var position = new ColumnExpr(null, PositionColumn, StoredType.Plain(GoodbType.Long));

            order.Add(
                new SqlOrderExpr(position, Descending: false, GoodbType.Long, CanBeNull: false)
            );
        }

        return (block with { Items = [.. items] }, order);
    }

    private static ColumnExpr ElementColumn(int index, GoodbType type) =>
        new(null, ElementName(index), StoredType.Plain(type));

    private static SqlOrderExpr ElementOrder(int index, GoodbType type) =>
        new(ElementColumn(index, type), Descending: false, type, CanBeNull: true);

    protected static string ElementName(int index) =>
        "c" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes the FROM of a block that is written as one piece of text, and its joins.</summary>
    protected void AppendSource(StringBuilder sb, SelectBlock block, bool numbered)
    {
        sb.Append(" FROM ").Append(RenderNamedSource(block.From));
        AppendJoins(sb, block.Joins, numbered);
    }

    private void AppendJoins(StringBuilder sb, IReadOnlyList<SqlJoinClause> joins, bool numbered)
    {
        foreach (var clause in joins)
        {
            if (clause is not SqlJoin join)
            {
                var computed = (ComputeJoin)clause;
                sb.Append(RenderCompute(computed, RenderExpr(computed.Value, numbered)));
                continue;
            }

            sb.Append(join.Kind == JoinKind.Left ? " LEFT JOIN " : " INNER JOIN ")
                .Append(RenderTableSource(join.Target))
                .Append(" ON ")
                .Append(RenderCondition(join.On, numbered));
        }
    }

    /// <summary>Writes a value computed once per row, where the dialect computes it among the joins.</summary>
    protected virtual string RenderCompute(ComputeJoin compute, string value) =>
        throw new NotSupportedException(
            "The dialect computes values before the joins are written."
        );

    /// <summary>Writes an aggregate of a value already written; <paramref name="value"/> is empty for a count.</summary>
    protected abstract string RenderAggregate(
        AggregateExpr aggregate,
        string value,
        AggregateFilter filter,
        IReadOnlyList<(string Sql, GoodbType Type)> distinctParts
    );

    // The rows of a table that a statement writes.
    private void AppendWhere(
        StringBuilder sb,
        IReadOnlyList<SqlExpr> where,
        TableRef table,
        string? alias
    ) =>
        Within(new TableSource(table, alias), [])
            .AppendWhere(sb, InstantRanges.Added(where, table, alias, _around), numbered: true);

    private void AppendWhere(StringBuilder sb, IReadOnlyList<SqlExpr> where, bool numbered)
    {
        if (where.Count > 0)
        {
            sb.Append(" WHERE ")
                .Append(
                    string.Join(
                        " AND ",
                        where.Select(x => RenderConjunct(x, where.Count, numbered))
                    )
                );
        }
    }

    // An '||' next to another condition needs its own parentheses, which the author did not have to write.
    private static string Conjunct(SqlExpr expr, int conjuncts, string sql) =>
        expr is LogicalExpr { Operator: LogicalOperator.Or } && conjuncts > 1
            ? "(" + sql + ")"
            : sql;

    private string RenderConjunct(SqlExpr expr, int conjuncts, bool numbered) =>
        Conjunct(expr, conjuncts, RenderCondition(expr, numbered));

    // A condition of the statement, down to the comparisons it is made of. Nothing around them compares, so they are
    // written bare, which lets the database search an index for them.
    private string RenderCondition(SqlExpr expr, bool numbered) =>
        expr switch
        {
            LogicalExpr l => RenderLogical(l, x => RenderCondition(x, numbered)),
            NotExpr n => "NOT " + Denied(n.Operand, RenderCondition(n.Operand, numbered)),
            GroupExpr g => "(" + RenderCondition(g.Inner, numbered) + ")",
            AnyOfExpr any => RenderAnyOf(any, numbered),
            _ => RenderBare(expr, numbered),
        };

    // One of several of which another is always there. Those that nothing is composed for are all there.
    private string RenderAnyOf(AnyOfExpr any, bool numbered)
    {
        if (_spliced is null)
        {
            var conditions = any.Conditions.Select(x =>
                RenderConjunct(
                    x is ConditionalExpr conditional ? conditional.Condition : x,
                    any.Conditions.Count,
                    numbered
                )
            );

            return "(" + string.Join(" OR ", conditions) + ")";
        }

        if (!any.Always.Any())
        {
            throw new InvalidOperationException(
                "Conditions that may all be left out are no value."
            );
        }

        var composer = new SqlComposer();
        ComposeAnyOf(composer, any, numbered, inConditionalWhere: false);

        return Splice(composer.Fragments());
    }

    private static string RenderLogical(LogicalExpr logical, Func<SqlExpr, string> render) =>
        logical.Operator == LogicalOperator.And
            ? Conjunct(logical.Left, 2, render(logical.Left))
                + " AND "
                + Conjunct(logical.Right, 2, render(logical.Right))
            : render(logical.Left) + " OR " + render(logical.Right);

    private string RenderNamedSource(RowSource source) =>
        source is PackedSource packed ? RenderPackedSource(packed)
        : source is HeldSource held ? Quote(held.Rows) + " " + Quote(held.Name)
        : RenderTableSource((TableSource)source);

    /// <summary>Writes all the rows of a block as one value (107).</summary>
    protected abstract string RenderPackedRows(PackedRowsExpr rows);

    /// <summary>Writes the rows of such a value as a source of them.</summary>
    protected abstract string RenderPackedSource(PackedSource source);

    /// <summary>Writes a condition that is always true, and that the database takes for a use of the column.</summary>
    protected abstract string RenderReadOfRow(string column);

    private string RenderTableSource(TableSource source) =>
        source.Alias is null
            ? QualifyTable(source.Table)
            : QualifyTable(source.Table) + " " + Quote(source.Alias);

    private IReadOnlyList<string> RenderSelectItem(
        SqlSelectItem item,
        bool distinct,
        bool numbered
    ) =>
        item switch
        {
            ExpressionItem x => [RenderItem(x, distinct, numbered)],
            CollectionItem x => RenderCollectionInItsOrdinals(x, numbered),
            _ => throw new System.NotSupportedException(
                $"Unknown select item: {item.GetType().Name}"
            ),
        };

    // Named after no column, so that an ORDER BY that names one still means the column.
    private string? ReadItem(ExpressionItem item, bool numbered) =>
        RenderRead(RenderExpr(item.Expr, numbered), item.Expr);

    // Rows are told apart as the values are compared.
    private string RenderItem(ExpressionItem item, bool distinct, bool numbered)
    {
        var sql =
            distinct && item.ValueType is { } type
                ? RenderOperand(RenderExpr(item.Expr, numbered), type)
                : RenderExpr(item.Expr, numbered);

        if (item is { Converted: { } to, ValueType: { } from })
        {
            var converted = RenderConverted(sql, item.Expr, from, to);
            var name = item.Alias ?? ((ColumnExpr)item.Expr).Column;

            return converted == sql && IsNamedByItsColumn(item)
                ? sql
                : converted + " AS " + Quote(name);
        }

        // What a 'distinct' compares by a collation has no name of its own.
        return item.Alias is null || (!distinct && IsNamedByItsColumn(item))
            ? sql
            : sql + " AS " + Quote(item.Alias);
    }

    private static bool IsNamedByItsColumn(ExpressionItem item) =>
        item.Alias is null || (item.Expr is ColumnExpr column && column.Column == item.Alias);

    // One entry more or less would shift the ordinal of every member after the collection.
    private IReadOnlyList<string> RenderCollectionInItsOrdinals(
        CollectionItem collection,
        bool numbered
    )
    {
        var entries = WithinRowsOf(collection).RenderCollection(collection, numbered);

        return entries.Count == collection.Columns.Count
            ? entries
            : throw new System.InvalidOperationException(
                $"{EnumMember} rendered {entries.Count} select entries for a collection of {collection.Columns.Count} columns."
            );
    }

    // With 'numbered' false, a parameter is written as its bind number between markers.
    protected string RenderExpr(SqlExpr expr, bool numbered = true) =>
        expr switch
        {
            ComparisonExpr c => Isolate(RenderBare(c, numbered), c.Type),
            InExpr x => Isolate(RenderBare(x, numbered), x.Type),
            InListExpr x => Isolate(RenderBare(x, numbered), x.Type),
            _ => RenderBare(expr, numbered),
        };

    // A chain of operators is as deep as it is long, and the frame of a method has room for every case of its 'switch':
    // those that a chain goes through are apart, or a long one overflows the stack of the compiler.
    private string RenderBare(SqlExpr expr, bool numbered) =>
        expr switch
        {
            ArithmeticExpr x => RenderTerms(x, numbered),
            LogicalExpr x => RenderConditions(x, numbered),
            ConcatExpr x => RenderConcatenation(x, numbered),
            TextFunctionExpr x => RenderTextCall(x, numbered),
            _ => RenderAnyOther(expr, numbered),
        };

    private string RenderConditions(LogicalExpr logical, bool numbered) =>
        RenderLogical(logical, x => RenderExpr(x, numbered));

    private string RenderConcatenation(ConcatExpr concat, bool numbered) =>
        RenderAsText(concat.Left, numbered) + " || " + RenderAsText(concat.Right, numbered);

    private string RenderTextCall(TextFunctionExpr function, bool numbered) =>
        RenderTextFunction(
            function.Function,
            RenderAsText(function.Text, numbered),
            function.Argument is null ? string.Empty : RenderAsText(function.Argument, numbered)
        );

    // An Int is one to every database as it stands; any other value is written with its type.
    private string RenderWritten(WrittenValueExpr written) =>
        written is { Input: NumberConstant number, Type: var type } && type == GoodbType.Int
            ? number.Text
            : WrittenLiteral(new SqlBind(written.Input, written.Type, []))
                + ParameterCast(written.Type.Name);

    private string RenderTerms(ArithmeticExpr arithmetic, bool numbered) =>
        arithmetic.Unit is { } unit
            ? RenderMoved(
                arithmetic,
                unit,
                RenderTerm(arithmetic.Left, arithmetic.Operator, isRight: false, numbered),
                RenderExpr(arithmetic.Right, numbered)
            )
        : arithmetic.IsOfDays
            ? RenderDays(
                arithmetic,
                RenderTerm(arithmetic.Left, arithmetic.Operator, isRight: false, numbered),
                RenderTerm(arithmetic.Right, arithmetic.Operator, isRight: true, numbered)
            )
        : RenderArithmetic(
            arithmetic,
            RenderTerm(arithmetic.Left, arithmetic.Operator, isRight: false, numbered),
            RenderTerm(arithmetic.Right, arithmetic.Operator, isRight: true, numbered)
        );

    private string RenderAnyOther(SqlExpr expr, bool numbered) =>
        expr switch
        {
            ColumnExpr { Alias: null } c => Quote(c.Column),
            ColumnExpr c => Quote(c.Alias!) + "." + Quote(c.Column),
            HeldValueExpr v => $"(SELECT {Quote(HeldValueExpr.Column)} FROM {Quote(v.Rows)})",
            OneExpr o => RenderOne(o.Type),
            ParamExpr p => (numbered ? Bound(p.Index) : Marked(p.Index)) + ParameterCast(p.Type),
            WrittenValueExpr w => RenderWritten(w),
            RowValueExpr r => ItemValue(ItemName(r.Column), r.Stored),
            ComparisonExpr c => RenderComparison(c, numbered),
            ComparedWholeExpr w => RenderComparedWhole(RenderExpr(w.Operand, numbered), w),
            NotExpr n => "NOT " + Denied(n.Operand, RenderExpr(n.Operand, numbered)),
            GroupExpr g => "(" + RenderExpr(g.Inner, numbered) + ")",
            NowExpr => NativeFunc("now"),
            NullExpr => "NULL",
            NegateExpr n => RenderNegation(n, RenderExpr(n.Operand, numbered)),
            CastExpr c => RenderCast(RenderExpr(c.Operand, numbered), c.From, c.To),
            TextCastExpr c => RenderTextCast(c, RenderExpr(c.Operand, numbered)),
            CollectionTextExpr c => RenderCollectionText(c, RenderExpr(c.Operand, numbered)),
            MapItemExpr c => RenderMapItem(
                c,
                RenderExpr(c.Map, numbered),
                RenderExpr(c.Key, numbered)
            ),
            JsonValueExpr c => RenderJsonValue(c, RenderExpr(c.Document, numbered)),
            KeyTextExpr { Value: ArithmeticExpr { Unit: not null } moved } c => RenderKeyText(
                "(" + RenderExpr(moved, numbered) + ")",
                c.Type
            ),
            KeyTextExpr c => RenderKeyText(RenderExpr(c.Value, numbered), c.Type),
            CollectionQuestionExpr c => RenderCollectionQuestion(
                c,
                RenderExpr(c.Column, numbered),
                c.Sought is null ? string.Empty : RenderExpr(c.Sought, numbered)
            ),
            CollectionChangeExpr c => RenderCollectionChange(
                c,
                RenderExpr(c.Column, numbered),
                RenderAsText(c.Operand, numbered),
                c.Value is null ? string.Empty : RenderAsText(c.Value, numbered)
            ),
            FitExpr f => RenderFit(f, RenderExpr(f.Operand, numbered)),
            ByteRangeExpr b => RenderByteRange(RenderExpr(b.Operand, numbered)),
            LikeExpr l => "(" + RenderLike(RenderAsText(l.Text, numbered), l.Pattern) + ")",
            CaseExpr c => "CASE WHEN "
                + RenderExpr(c.Condition, numbered)
                + " THEN "
                + RenderBranch(c.Then, c, numbered)
                + " ELSE "
                + RenderBranch(c.Otherwise, c, numbered)
                + " END",
            FilledExpr f => RenderFilled(f.Literal),
            NextPositionExpr n => RenderNextPosition(n.Next),
            GuardedExpr g => "CASE WHEN "
                + string.Join(
                    " AND ",
                    g.Guards.Select(x => RenderExpr(x, numbered) + " IS NOT NULL")
                )
                + " THEN "
                + RenderExpr(g.Value, numbered)
                + " END",
            CoalesceExpr c => RenderChain(c, numbered),
            DatabaseCallExpr c => RenderCall(c, numbered),
            ExistsExpr x => RenderExists(x, numbered),
            InExpr x => RenderIn(x, numbered),
            InListExpr x => RenderMembership(x, numbered),
            IsNullExpr n => RenderTested(n.Operand, numbered)
                + (n.Negated ? " IS NOT NULL" : " IS NULL"),
            CheckConditionExpr c => "(" + IndexCondition(c.Condition) + ")",
            SameKeyValueExpr s => RenderSameKeyValue(
                RenderExpr(s.Column, numbered),
                RenderExpr(s.Value, numbered),
                s.Column.Type
            ),
            _ => RenderOverRows(expr, numbered),
        };

    private string RenderChain(CoalesceExpr chain, bool numbered) =>
        "COALESCE("
        + string.Join(
            ", ",
            CoalesceChain.ValuesOf(chain).Select(x => RenderBranch(x, chain, numbered))
        )
        + ")";

    // Apart from the others: in a Debug build each arm takes room in the frame of its method, which a long expression
    // enters hundreds of times.
    private string RenderOverRows(SqlExpr expr, bool numbered) =>
        expr switch
        {
            ConditionalExpr cond => _spliced is not null
                ? SpliceOrNull(RenderExpr(cond.Condition, numbered), cond.Guards)
                : RenderExpr(cond.Condition, numbered),
            ScalarExpr x => "(" + RenderBlock(x.Block, numbered) + ")",
            ExistsBlockExpr x => (x.Negated ? "NOT EXISTS (" : "EXISTS (")
                + RenderBlock(x.Block, numbered)
                + ")",
            AggregateExpr a => RenderAggregate(
                a,
                a.Value is null ? string.Empty : RenderExpr(a.Value, numbered),
                new AggregateFilter(
                    FilterClause(a.Filter, numbered),
                    a.DistinctIncludesNull ? NullFilterClause(a, numbered) : string.Empty
                ),
                a.DistinctParts.Count == 0
                    ? []
                    : [.. a.DistinctParts.Select(x => (RenderExpr(x.Expr, numbered), x.Type))]
            ),
            MomentPartExpr m => RenderMomentPart(RenderExpr(m.Moment, numbered), m.Part),
            InZoneExpr z => RenderInZone(
                z,
                RenderExpr(z.Instant, numbered),
                RenderExpr(z.Zone, numbered)
            ),
            InstantOfPlaceExpr i => RenderInstantOfPlace(
                i,
                RenderExpr(i.Day, numbered),
                RenderExpr(i.Time, numbered),
                RenderExpr(i.Zone, numbered)
            ),
            DateExpr d => WrittenLiteral(new DateConstant(d.Date), "Date"),
            TimeExpr t => WrittenLiteral(new TimeConstant(t.Ticks), "Time"),
            UtcMidnightExpr m => RenderUtcMidnight(RenderExpr(m.Day, numbered), m.Days),
            NotTrueExpr n => "(" + RenderExpr(n.Condition, numbered) + ") IS NOT TRUE",
            PackedRowsExpr p => RenderPackedRows(p),
            ReadsRowExpr r => RenderReadOfRow(RenderExpr(r.Column, numbered)),
            RowNumberExpr r => "row_number() OVER ("
                + PartitionClause(r.PartitionBy, numbered)
                + OrderByClause(r.OrderBy, numbered).TrimStart()
                + ")",
            WithinFirstExpr w => RenderExpr(w.Place, numbered) + " <= " + Value(w.Count, numbered),
            _ => throw new System.NotSupportedException(
                $"Unknown expression: {expr.GetType().Name}"
            ),
        };

    // A unit that calls a function with no name here throws before it runs (042), so any of its names does for the
    // text that is never sent.
    private string RenderCall(DatabaseCallExpr call, bool numbered)
    {
        var name = call.Function.NameIn(Database) ?? call.Function.Targets[0].Name;

        var written = name.Schema is null
            ? Quote(name.Name)
            : Quote(name.Schema) + "." + Quote(name.Name);

        var arguments = call.Arguments.Select(
            (x, i) => RenderArgument(RenderExpr(x, numbered), x, call.Function.Parameters[i])
        );

        return written + "(" + string.Join(", ", arguments) + ")";
    }

    /// <summary>Writes a value where a text is wanted.</summary>
    protected virtual string RenderAsText(SqlExpr expression, bool numbered) =>
        RenderExpr(expression, numbered);

    /// <summary>Writes one of the values that <paramref name="whole"/> takes.</summary>
    protected virtual string RenderBranch(SqlExpr branch, SqlExpr whole, bool numbered) =>
        RenderExpr(branch, numbered);

    /// <summary>Writes an argument of a function of the database, already written.</summary>
    protected virtual string RenderArgument(
        string sql,
        SqlExpr argument,
        FunctionParameter parameter
    ) => sql;

    /// <summary>Writes a value that the schema fills in, given as PostgreSQL reads it.</summary>
    protected virtual string RenderFilled(string literal) => literal;

    /// <summary>Writes it where it is the default of a column.</summary>
    protected virtual string RenderColumnDefault(string literal) => RenderFilled(literal);

    /// <summary>Writes the number one as an operand of <paramref name="type"/>.</summary>
    protected virtual string RenderOne(GoodbType type) => "1";

    /// <summary>Writes arithmetic over operands already written.</summary>
    protected virtual string RenderArithmetic(
        ArithmeticExpr arithmetic,
        string left,
        string right
    ) =>
        left
        + arithmetic.Operator switch
        {
            ArithmeticOperator.Add => " + ",
            ArithmeticOperator.Subtract => " - ",
            ArithmeticOperator.Multiply => " * ",
            ArithmeticOperator.Divide => " / ",
            _ => " % ",
        }
        + right;

    /// <summary>
    /// Writes a date with a number of days, or the days between two dates, over sides already written (117). A result that
    /// the database does not have makes the statement fail, and is never a null.
    /// </summary>
    protected abstract string RenderDays(ArithmeticExpr arithmetic, string left, string right);

    /// <summary>
    /// Writes an instant with a duration, over sides already written (126). A result that the database does not have makes
    /// the statement fail, and is never a null.
    /// </summary>
    protected abstract string RenderMoved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    );

    // The space keeps two minus signs from starting a comment.
    protected virtual string RenderNegation(NegateExpr negation, string operand) =>
        "- " + (AsWritten(negation.Operand) is ArithmeticExpr ? "(" + operand + ")" : operand);

    /// <summary>Writes a collection of values as one JSON text. SQLite stores it as one, so it is the column itself.</summary>
    protected virtual string RenderCollectionText(CollectionTextExpr collection, string sql) => sql;

    /// <summary>Writes the value of one key of a map, over operands already written.</summary>
    protected abstract string RenderMapItem(MapItemExpr item, string map, string key);

    /// <summary>Writes a value as its text, or a text as the value that it writes, over an operand already written (092).</summary>
    protected abstract string RenderTextCast(TextCastExpr cast, string operand);

    /// <summary>Writes a typed optional value read along a key path inside a <c>Json</c> document (089).</summary>
    protected abstract string RenderJsonValue(JsonValueExpr json, string document);

    /// <summary>Writes a value as the text that names it as a key of a stored map.</summary>
    protected abstract string RenderKeyText(string value, GoodbType type);

    /// <summary>Writes a question about a collection of values, over operands already written.</summary>
    protected abstract string RenderCollectionQuestion(
        CollectionQuestionExpr question,
        string column,
        string sought
    );

    /// <summary>Writes the column of a collection of values as a change leaves it, over operands already written.</summary>
    protected abstract string RenderCollectionChange(
        CollectionChangeExpr change,
        string column,
        string operand,
        string value
    );

    /// <summary>Writes a number of one type where another is wanted.</summary>
    protected abstract string RenderCast(string sql, GoodbType from, GoodbType to);

    /// <summary>
    /// Writes a text function over operands already written; <paramref name="argument"/> is empty for the functions
    /// that take none. What answers yes or no is written so that it can be an operand itself.
    /// </summary>
    protected abstract string RenderTextFunction(
        TextFunction function,
        string text,
        string argument
    );

    /// <summary>Writes a part of a <c>LocalDateTime</c> or of a <c>Date</c> already written (093).</summary>
    protected abstract string RenderMomentPart(string moment, MomentPart part);

    /// <summary>Writes the time on the wall of a zone at an instant, both already written (093).</summary>
    /// <param name="inZone">What is written, which says whether the name was judged before the statement is sent.</param>
    /// <param name="instant">The instant.</param>
    /// <param name="zone">The name of the zone.</param>
    protected abstract string RenderInZone(InZoneExpr inZone, string instant, string zone);

    /// <summary>Writes the instant at which the clocks of a zone show a date and a time, all already written (109).</summary>
    /// <param name="instant">What is written, which says of what kind each part is.</param>
    /// <param name="day">The date.</param>
    /// <param name="time">The time of day.</param>
    /// <param name="zone">The name of the zone.</param>
    protected abstract string RenderInstantOfPlace(
        InstantOfPlaceExpr instant,
        string day,
        string time,
        string zone
    );

    /// <summary>Writes the instant at which a day begins in UTC, as a column of instants holds it (093).</summary>
    /// <param name="day">The day that it is counted from, already written.</param>
    /// <param name="days">How many days after it; negative for one before.</param>
    protected abstract string RenderUtcMidnight(string day, int days);

    /// <summary>Writes the case-sensitive match of a text against a pattern of the unit.</summary>
    protected abstract string RenderLike(string text, LikePattern pattern);

    /// <summary>A text literal of the statement.</summary>
    protected static string TextLiteral(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>Rounds a computed Decimal to what a <c>decimal</c> holds.</summary>
    protected abstract string RenderFit(FitExpr fit, string operand);

    /// <summary>
    /// Writes a number that a <c>Byte</c> takes. A dialect that can make the statement fail for one outside 0 to 255
    /// does so, writing the number once and keeping NULL.
    /// </summary>
    protected abstract string RenderByteRange(string sql);

    // A member of 'group { … }' is put as it is where it is read, without the parentheses that an author would have to
    // write, so what an operator takes is asked of the tree.
    private static string Denied(SqlExpr operand, string sql) =>
        operand is LogicalExpr ? "(" + sql + ")" : sql;

    // A condition is no operand of '=', of IN or of IS NULL without parentheses.
    private string RenderTested(SqlExpr operand, bool numbered)
    {
        var sql = RenderExpr(operand, numbered);

        var isCondition =
            operand
            is LogicalExpr
                or NotExpr
                or ComparisonExpr
                or InExpr
                or InListExpr
                or IsNullExpr
                or ExistsBlockExpr { Negated: true };

        return isCondition ? "(" + sql + ")" : sql;
    }

    // A cast for which the dialect writes nothing leaves its operand beside the operator around it.
    private SqlExpr AsWritten(SqlExpr operand) =>
        operand is CastExpr cast && RenderCast(string.Empty, cast.From, cast.To).Length == 0
            ? AsWritten(cast.Operand)
            : operand;

    // An operand that binds less tightly than the operation around it keeps its own grouping, as in the tree.
    private string RenderTerm(
        SqlExpr operand,
        ArithmeticOperator around,
        bool isRight,
        bool numbered
    )
    {
        var sql = RenderExpr(operand, numbered);

        var needsGroup =
            AsWritten(operand) is ArithmeticExpr inner
            && (
                Precedence(inner.Operator) < Precedence(around)
                || (isRight && Precedence(inner.Operator) == Precedence(around))
            );

        var divides =
            isRight
            && Precedence(around) == Precedence(ArithmeticOperator.Divide)
            && operand is AggregateExpr aggregate
            && IsWrittenAsQuotient(aggregate);

        return needsGroup || divides || operand is NegateExpr ? "(" + sql + ")" : sql;
    }

    // Both dialects write an average as its sum over its count, except a Decimal and a Float, which a call closes.
    private static bool IsWrittenAsQuotient(AggregateExpr aggregate) =>
        aggregate.Function == AggregateFunction.Average
        && aggregate.Type != GoodbType.Decimal
        && aggregate.Type.Name != "Float";

    private static int Precedence(ArithmeticOperator operation) =>
        operation is ArithmeticOperator.Add or ArithmeticOperator.Subtract ? 1 : 2;

    private string RenderIn(InExpr expr, bool numbered)
    {
        if (expr.Items.Count == 0)
        {
            return expr.Negated ? "TRUE" : "FALSE";
        }

        var sides = expr
            .Items.Select(x => RenderSides(expr.Operand, x, expr.Type, numbered))
            .ToList();

        var items = sides.Select(x => x.Right);

        return sides[0].Left
            + (expr.Negated ? " NOT IN (" : " IN (")
            + string.Join(", ", items)
            + ")";
    }

    /// <summary>
    /// Membership of <paramref name="operand"/>, already written for a comparison as <paramref name="type"/>, in the
    /// list of <paramref name="elementType"/> bound at <paramref name="placeholder"/>.
    /// </summary>
    protected abstract string RenderInList(
        string operand,
        string placeholder,
        bool negated,
        GoodbType elementType,
        GoodbType type
    );

    protected static string Marked(int index) =>
        Marker + index.ToString(CultureInfo.InvariantCulture) + Marker;

    private string RenderRefresh(RefreshStatement refresh) =>
        KeepsRowsOfViews
            ? $"REFRESH MATERIALIZED VIEW {(refresh.IsConcurrent ? "CONCURRENTLY " : "")}{QualifyTable(refresh.View)}"
            : string.Empty;

    private string RenderDelete(DeleteStatement delete)
    {
        var sb = new StringBuilder();
        sb.Append("DELETE FROM ").Append(QualifyTable(delete.Table));
        AppendAlias(sb, delete.Alias);
        AppendWhere(sb, delete.Where, delete.Table, delete.Alias);
        AppendReturning(sb, delete.Returning);
        return sb.ToString();
    }

    private string RenderUpdate(UpdateStatement update)
    {
        if (update.Selection is { } selection)
        {
            return RenderBoundedUpdate(update, selection);
        }

        var sb = new StringBuilder();
        sb.Append("UPDATE ").Append(QualifyTable(update.Table));
        AppendAlias(sb, update.Alias);
        sb.Append(" SET ");
        sb.Append(RenderAssignments(update.Assignments));

        if (
            ComputesAssignmentsRowByRow
            && update.Assignments.Any(x => SqlInspect.ContainsSubquery(x.Value))
        )
        {
            // The values of an update with a 'FROM' are computed for every row before one is written.
            sb.Append(" FROM (SELECT 1) AS ")
                .Append(Quote(update.Alias == "__once" ? "__one" : "__once"));
        }

        AppendWhere(sb, update.Where, update.Table, update.Alias);
        AppendReturning(sb, update.Returning);
        return sb.ToString();
    }

    private string RenderBoundedUpdate(UpdateStatement update, UpdateSelection selection)
    {
        var alias = update.Alias!;
        var chosen = alias == "__chosen" ? "__chosen_rows" : "__chosen";
        var quotedAlias = Quote(alias);
        var quotedChosen = Quote(chosen);
        var table = QualifyTable(update.Table);
        var sb = new StringBuilder();

        sb.Append("WITH ").Append(quotedChosen).Append(" AS MATERIALIZED (SELECT ");

        for (var i = 0; i < selection.KeyColumns.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(quotedAlias)
                .Append('.')
                .Append(Quote(selection.KeyColumns[i]))
                .Append(" AS ")
                .Append(Quote("__k" + i.ToString(CultureInfo.InvariantCulture)));
        }

        sb.Append(" FROM ").Append(table).Append(" AS ").Append(quotedAlias);
        AppendJoins(sb, selection.OrderJoins, numbered: true);
        AppendWhere(sb, update.Where, update.Table, update.Alias);
        sb.Append(OrderByClause(selection.OrderBy, numbered: true));
        sb.Append(" LIMIT ").Append(Value(selection.Take, numbered: true));

        if (LocksRows)
        {
            sb.Append(" FOR UPDATE OF ").Append(quotedAlias);

            if (selection.SkipLocked)
            {
                sb.Append(" SKIP LOCKED");
            }
        }

        sb.Append(")\nUPDATE ")
            .Append(table)
            .Append(" AS ")
            .Append(quotedAlias)
            .Append(" SET ")
            .Append(RenderAssignments(update.Assignments))
            .Append(" FROM ")
            .Append(quotedChosen)
            .Append(" WHERE ");

        for (var i = 0; i < selection.KeyColumns.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(" AND ");
            }

            sb.Append(quotedAlias)
                .Append('.')
                .Append(Quote(selection.KeyColumns[i]))
                .Append(" = ")
                .Append(quotedChosen)
                .Append('.')
                .Append(Quote("__k" + i.ToString(CultureInfo.InvariantCulture)));
        }

        AppendReturning(sb, update.Returning);

        return sb.ToString();
    }

    protected void AppendAlias(StringBuilder sb, string? alias)
    {
        if (alias is not null)
        {
            sb.Append(" AS ").Append(Quote(alias));
        }
    }

    private string RenderExists(ExistsExpr exists, bool numbered)
    {
        var sb = new StringBuilder("EXISTS (SELECT 1 FROM (SELECT 1) AS \"__one\"");
        var inner = Within(from: null, exists.Joins);
        inner.AppendJoins(sb, exists.Joins, numbered);

        var bounded = InstantRanges.Added(exists, _around);
        var conditions = bounded.Select(x => inner.RenderConjunct(x, bounded.Count, numbered));

        return sb.Append(" WHERE ").Append(string.Join(" AND ", conditions)).Append(')').ToString();
    }

    protected void AppendReturning(StringBuilder sb, IReadOnlyList<ColumnExpr>? columns)
    {
        if (columns is null || columns.Count == 0)
        {
            return;
        }

        var returned = columns.Select(x => RenderRead(Quote(x.Column), x) ?? Quote(x.Column));

        sb.Append(" RETURNING ").Append(string.Join(", ", returned));
    }

    private static (bool NeedsKeyword, bool NeedsStart) AppendPlainAndAdvance(
        SqlComposer composer,
        string text,
        EquatableArray<string> outerGuards,
        bool needsKeyword,
        bool needsStart,
        ConditionClause clause
    )
    {
        AppendPlainPart(composer, text, outerGuards, needsKeyword, needsStart, clause);

        return outerGuards.Count > 0 ? (false, false) : (needsKeyword, needsStart);
    }

    private static void AppendPlainPart(
        SqlComposer composer,
        string text,
        EquatableArray<string> outerGuards,
        bool conditionKeyword,
        bool startsConditions,
        ConditionClause clause
    )
    {
        if (outerGuards.Count == 0)
        {
            composer.Append(text);
            return;
        }

        composer.Append(
            new SqlFragment(
                text,
                outerGuards,
                ConditionKeyword: conditionKeyword,
                StartsConditions: startsConditions
            )
            {
                Clause = clause,
            }
        );
    }

    private static (bool NeedsKeyword, bool NeedsStart) AppendSplicedGroup(
        SqlComposer composer,
        IReadOnlyList<SqlFragment> fragments,
        EquatableArray<string> outerGuards,
        bool inConditionalWhere,
        bool needsKeyword,
        bool needsStart,
        ConditionClause clause
    )
    {
        foreach (var inner in fragments)
        {
            var guards = SqlFragment.MergeGuards(outerGuards, inner.Guards);
            var otherwiseGuards = SqlFragment.MergeGuards(outerGuards, inner.OtherwiseGuards);
            var depth = inConditionalWhere ? inner.ConditionDepth + 1 : inner.ConditionDepth;

            if (needsKeyword && !inner.ConditionKeyword)
            {
                composer.Append(
                    inner with
                    {
                        Guards = guards,
                        ConditionKeyword = true,
                        StartsConditions = needsStart,
                        ConditionDepth = 0,
                        OtherwiseGuards = otherwiseGuards,
                        Clause = clause,
                    }
                );

                needsKeyword = false;
                needsStart = false;
            }
            else if (guards.Count == 0 && inner.Among is null && !inner.ConditionKeyword)
            {
                composer.Append(inner.Text);
            }
            else
            {
                composer.Append(
                    inner with
                    {
                        Guards = guards,
                        OtherwiseGuards = otherwiseGuards,
                        ConditionDepth =
                            inner.ConditionKeyword || inner.StartsConditions ? depth : 0,
                    }
                );
            }
        }

        return (needsKeyword, needsStart);
    }
}
