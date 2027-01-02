using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// A structured, provider-neutral intermediate representation of the SQL statements the generator produces
/// (spec FR-059/FR-060; 005 FR-003). Emitters build these nodes — with database names already resolved
/// (FR-052/FR-054) but with NO dialect lexical choices baked in (no quoting style, placeholder form, casts,
/// type names, or native-function spelling) — and a per-dialect <see cref="Dialects.ISqlDialectRenderer"/>
/// renders each node to text at build time, once per target dialect. Nodes are emit-time scaffolding
/// (downstream of the cached parse models), so determinism — not pipeline equatability — is what matters.
/// </summary>
internal abstract record SqlStatement;

/// <summary>A (optionally schema-qualified) table reference; names already resolved (FR-045/FR-052).</summary>
/// <param name="Schema">The database schema.</param>
/// <param name="Name">The table name.</param>
/// <param name="IsNameExplicit">Whether <c>@table</c> gave the name, which is then the whole name on SQLite (027).</param>
internal sealed record TableRef(string? Schema, string Name, bool IsNameExplicit = false);

/// <summary>A column definition for DDL: resolved name, GoodbQL value type (the renderer maps it to a
/// dialect SQL type), nullability, key, and an optional literal DEFAULT (e.g. the concurrency token, 012).</summary>
internal sealed record ColumnDef(
    string Name,
    GoodbType DslType,
    bool NotNull,
    bool PrimaryKey,
    string? Default = null,
    // The member of the entity that the column holds, which the schema snapshot records.
    string? Member = null
)
{
    /// <summary>Whether the database fills the column at the insert (029 FR-003).</summary>
    public bool IsGenerated { get; init; }

    /// <summary>Whether it is the version of <c>@concurrency</c>, whose first value an insert writes (029).</summary>
    public bool IsVersion { get; init; }

    /// <summary>The session value that the column takes when an insert names none, where a database has one (041).</summary>
    public SessionExpr? SessionDefault { get; init; }

    /// <summary>The function of the database that gives the column of a row that names no value (066).</summary>
    public DatabaseCallExpr? CallDefault { get; init; }

    /// <summary>What the database computes of the row and keeps in the column (116), or null for one that is written.</summary>
    public IndexExpression? Kept { get; init; }

    /// <summary>The PostgreSQL type of the column, or null for that of its value type (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    public StoredType Stored => new(DslType, ColumnType);

    /// <summary>
    /// Whether an insert that gives it no value leaves the column out, for the <c>DEFAULT</c> of the table to fill (125). The
    /// value of a session and the version of a row are written by the insert.
    /// </summary>
    public bool IsLeftToTheTable =>
        !IsGenerated
        && !IsVersion
        && Kept is null
        && (Default is not null || CallDefault is not null);

    /// <summary>Whether the database has a value for a row that gives none, of the schema or of the session.</summary>
    public bool HasDefault =>
        Default is not null || SessionDefault is not null || CallDefault is not null;
}

/// <summary>
/// A value supplied to an INSERT/UPDATE: a bound positional parameter (optionally a JSON value, which some
/// dialects cast) or an inline native function call. The renderer turns it into dialect text — keeping
/// <c>$1::jsonb</c> / <c>?</c> / <c>now()</c> spelling out of the neutral IR (005 D8/D10).
/// </summary>
internal abstract record SqlValue
{
    /// <summary>The column that takes the value, where <c>@postgres::column_type</c> gave its type (044).</summary>
    public ColumnCast? Cast { get; init; }
}

/// <summary>
/// A bound positional parameter at one-based <paramref name="Index"/>, for a column of GoodbQL type
/// <paramref name="DslType"/> (<see langword="null"/> for a reference, whose key never needs a cast).
/// </summary>
internal sealed record ParamValue(int Index, GoodbType? DslType) : SqlValue;

/// <summary>
/// A value that the schema fills in (029), written in the text of the statement as the column definition writes it.
/// </summary>
internal sealed record FilledValue(string Literal) : SqlValue;

/// <summary>A value the database computes (025).</summary>
internal sealed record ComputedValue(SqlExpr Expr) : SqlValue;

/// <summary>
/// The position after the highest of the rows of <paramref name="Table"/> that meet <paramref name="OfOwner"/>, or
/// <paramref name="Start"/> without one (034). It is computed by the statement that inserts the row.
/// </summary>
internal sealed record NextPositionValue(TableRef Table, string Column, SqlExpr OfOwner, long Start)
    : SqlValue
{
    /// <summary>
    /// Of an insert from a list (055), the owner of each item: the rows of one owner take positions one after the
    /// other, in the order of the list. Null for an insert of one row.
    /// </summary>
    public EquatableArray<SqlExpr>? PartitionedBy { get; init; }
}

/// <summary>
/// A value that is written only when the shared parts of the key it comes from are those of the row (040): the statement
/// fails at the first that differs, so that it writes no row.
/// </summary>
internal sealed record SharedPartValue(SqlValue Value, EquatableArray<SharedPartTest> Tests)
    : SqlValue;

/// <summary>One shared part of a key, and what the row holds for it.</summary>
/// <param name="Claimed">The part of the key; NULL when there is no key, which is not compared.</param>
/// <param name="Held">What the row holds once it is written.</param>
/// <param name="Type">What the two are compared as.</param>
/// <param name="Failure">The text the statement fails with.</param>
internal sealed record SharedPartTest(
    SqlExpr Claimed,
    SqlExpr Held,
    GoodbType Type,
    string Failure
);

/// <summary>An INSERT with one <see cref="SqlValue"/> per column (declaration order) and an optional <c>RETURNING</c> list.</summary>
internal sealed record InsertStatement(
    TableRef Table,
    IReadOnlyList<string> Columns,
    IReadOnlyList<SqlValue> Values,
    IReadOnlyList<ColumnExpr>? Returning = null,
    ConflictResolution? OnConflict = null
) : SqlStatement
{
    /// <summary>Whether a value is written over a column that the database numbers (029 FR-008).</summary>
    public bool OverridesGeneratedKey { get; init; }

    /// <summary>The lists whose items are the rows (055); null for an insert of one row.</summary>
    public InsertedRows? Rows { get; init; }

    /// <summary>How an insert from a list orders its returned rows by their input items (080); null without <c>order by</c>.</summary>
    public OrderedInsert? OrderByItem { get; init; }

    /// <summary>The columns that an insert leaves out, for the <c>DEFAULT</c> of the table to fill in every database (125).</summary>
    public IReadOnlyList<string> LeftColumns { get; init; } = [];

    /// <summary>Whether the table calls a function of the database for a column that the insert leaves to it (125).</summary>
    public bool HasTableCall { get; init; }

    /// <summary>
    /// The default of a key that SQLite numbers, without a look at the <c>DEFAULT</c> of the column: its insert writes it
    /// (125). Null without such a key, or where the insert has it among its values.
    /// </summary>
    public SqlAssignment? RowNumber { get; init; }
}

/// <summary>How an insert from a list orders its returned rows by their input items (080).</summary>
/// <param name="GeneratedKey">The <c>@generated</c> primary key column to order by when the database numbers it; null when joining back to the items.</param>
/// <param name="JoinKey">The columns that match each written row to its item (primary key or conflict target), none of which may be missing; empty when <paramref name="GeneratedKey"/> is set.</param>
internal sealed record OrderedInsert(string? GeneratedKey, EquatableArray<ColumnExpr> JoinKey)
{
    /// <summary>
    /// What else tells the items of one key apart where a conflict is ignored; unlike the key, a value may be missing.
    /// </summary>
    public EquatableArray<ColumnExpr> ToldApartBy { get; init; } = new([]);
}

/// <summary>
/// Selects one row per item of a list after <c>INSERT … ON CONFLICT (target) DO NOTHING</c> (080 FR-021),
/// joining the items to <paramref name="Table"/> by <paramref name="Key"/>.
/// </summary>
internal sealed record SelectKeptRowsStatement(
    TableRef Table,
    InsertedRows Rows,
    EquatableArray<ColumnExpr> Returning,
    EquatableArray<ColumnExpr> Key,
    EquatableArray<SqlValue> KeyValues,
    bool OrderByItem
) : SqlStatement
{
    /// <summary>The columns of the key where a missing value meets a missing one (101).</summary>
    public EquatableArray<string> SameNulls { get; init; } = new([]);
}

/// <summary>What an INSERT does when a row with the key of <paramref name="Key"/> exists (023).</summary>
/// <param name="Key">The columns of the primary key, of one unique constraint or of a partial unique index; none
/// for <c>on conflict ignore</c> without a target.</param>
/// <param name="Update">The change to the existing row; null leaves it as it is (<c>DO NOTHING</c>).</param>
/// <param name="PrimaryKey">The primary key of the table when it is one column; null for a key of several.</param>
internal sealed record ConflictResolution(
    IReadOnlyList<string> Key,
    ConflictUpdate? Update,
    PrimaryKeyColumn? PrimaryKey
)
{
    /// <summary>The condition of the partial unique index over the key (063), or null for a constraint.</summary>
    public CheckCondition? Condition { get; init; }

    /// <summary>The columns of the key whose nulls the index takes for one value (101); none for a constraint.</summary>
    public IReadOnlyList<IndexColumn> SameNulls { get; init; } = [];

    /// <summary>Whether <paramref name="column"/> is one of <see cref="SameNulls"/>.</summary>
    public bool HasSameNulls(string column) => SameNulls.Any(x => x.Column == column);

    /// <summary>
    /// The columns of the table, which the condition may read whether an insert from a list (055) writes them or not;
    /// empty for every other insert.
    /// </summary>
    public IReadOnlyList<ColumnExpr> Columns { get; init; } = [];

    /// <summary>
    /// The entity, GoodbQL key members and list parameter of a list upsert (<c>else update</c>); null otherwise.
    /// </summary>
    public ListUpsertTarget? ListTarget { get; init; }
}

/// <summary>Identifies the entity, <c>matched by</c> members and list parameter of a list upsert.</summary>
/// <param name="Entity">The entity written, as <c>module.Entity</c>.</param>
/// <param name="Members">The members that <c>matched by</c> names, in order.</param>
/// <param name="Parameter">The parameter that holds the list.</param>
internal sealed record ListUpsertTarget(
    string Entity,
    EquatableArray<string> Members,
    string Parameter
);

/// <summary>A primary key of one column and the GoodbQL type of its values.</summary>
internal sealed record PrimaryKeyColumn(string Column, string DslType);

/// <summary>The <c>DO UPDATE</c> of an INSERT.</summary>
/// <param name="RowAlias">The name the existing row has in the assignments and condition.</param>
/// <param name="Assignments">What is written to it.</param>
/// <param name="Condition">Optional <c>WHERE</c> guard on <c>DO UPDATE</c> (083 FR-010..FR-012).</param>
internal sealed record ConflictUpdate(
    string RowAlias,
    IReadOnlyList<SqlAssignment> Assignments,
    SqlExpr? Condition = null
);

/// <summary>A DELETE with a WHERE clause and an optional <c>RETURNING</c> column list (003 FR-017).</summary>
internal sealed record DeleteStatement(
    TableRef Table,
    IReadOnlyList<SqlExpr> Where,
    IReadOnlyList<ColumnExpr>? Returning = null,
    string? Alias = null
) : SqlStatement;

/// <summary>
/// A REFRESH of a materialized view (099); empty for a dialect that keeps no rows of views, to which it is never sent.
/// </summary>
/// <param name="View">The view.</param>
/// <param name="IsConcurrent">Whether who reads the view does not wait for it.</param>
internal sealed record RefreshStatement(TableRef View, bool IsConcurrent) : SqlStatement;

/// <summary>The call of a function of the database by itself (110), whose result nobody reads.</summary>
internal sealed record CallStatement(DatabaseCallExpr Call) : SqlStatement;

/// <summary>What gives the position of each row that an <see cref="InsertItemsStatement"/> writes.</summary>
/// <param name="Column">The column of the position.</param>
/// <param name="Appends">
/// Whether the rows go after the last one of the owner; otherwise the positions are those of the items, from zero.
/// </param>
internal sealed record ItemPosition(string Column, bool Appends);

/// <summary>What an <see cref="InsertItemsStatement"/> does with a row whose key is taken.</summary>
internal enum ItemConflict
{
    /// <summary>Nothing is expected to take it.</summary>
    None,

    /// <summary>The row that is there stays.</summary>
    Skip,

    /// <summary>The row that is there takes the values of the new one.</summary>
    Replace,
}

/// <summary>
/// Inserts into the table of a collection (048) one row for each item of the lists that are bound, all of one length.
/// The columns of the owner are the first parameters, and the lists follow them, one for each column of the items.
/// </summary>
/// <param name="Table">The table.</param>
/// <param name="OwnerColumns">The columns of the key of the owner.</param>
/// <param name="OwnerTypes">The type of each of those columns.</param>
/// <param name="ItemColumns">The columns that the lists give.</param>
/// <param name="ItemTypes">The type of each of those columns, which says what its values are cast to.</param>
/// <param name="Position">The position of a <c>List</c>, which no list gives; null for another collection.</param>
/// <param name="Key">The columns of the primary key.</param>
/// <param name="OnConflict">What is done with a row whose key is taken.</param>
internal sealed record InsertItemsStatement(
    TableRef Table,
    EquatableArray<string> OwnerColumns,
    EquatableArray<StoredType> OwnerTypes,
    EquatableArray<string> ItemColumns,
    EquatableArray<StoredType> ItemTypes,
    ItemPosition? Position,
    EquatableArray<string> Key,
    ItemConflict OnConflict
) : SqlStatement;

/// <summary>
/// Deletes the rows of one owner that are equal to one of the items that are given, column by column, NULL being equal
/// to NULL (048). Its parameters are the parts of the key of the owner and then one list for each column of an item.
/// </summary>
internal sealed record DeleteItemsStatement(
    TableRef Table,
    EquatableArray<string> OwnerColumns,
    EquatableArray<StoredType> OwnerTypes,
    EquatableArray<string> ItemColumns,
    EquatableArray<StoredType> ItemTypes
) : SqlStatement;

/// <summary>A SET assignment in an UPDATE: <c>"column" = &lt;value&gt;</c> (value rendered per dialect).</summary>
internal sealed record SqlAssignment(string Column, SqlValue Value);

/// <summary>
/// Selects a bounded set of rows of an <c>update</c> in a materialized CTE before updating them by primary key.
/// </summary>
/// <param name="KeyColumns">The columns of the table's primary key, in key order.</param>
/// <param name="OrderBy">Optional <c>ORDER BY</c> terms for choosing the rows.</param>
/// <param name="OrderJoins">Joins introduced by navigations in <paramref name="OrderBy"/>.</param>
/// <param name="Take">The <c>LIMIT</c> bound.</param>
/// <param name="SkipLocked">Whether PostgreSQL adds <c>SKIP LOCKED</c> to <c>FOR UPDATE</c>.</param>
internal sealed record UpdateSelection(
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<SqlOrderExpr> OrderBy,
    IReadOnlyList<SqlJoin> OrderJoins,
    SqlLimit Take,
    bool SkipLocked
);

/// <summary>An UPDATE with SET assignments, a WHERE clause, and an optional <c>RETURNING</c> list (003 FR-017).</summary>
internal sealed record UpdateStatement(
    TableRef Table,
    IReadOnlyList<SqlAssignment> Assignments,
    IReadOnlyList<SqlExpr> Where,
    IReadOnlyList<ColumnExpr>? Returning = null,
    string? Alias = null
) : SqlStatement
{
    /// <summary>When set, selects the rows to update in a materialized CTE bounded by <c>take</c>.</summary>
    public UpdateSelection? Selection { get; init; }
}

/// <summary>A <c>CREATE SCHEMA IF NOT EXISTS</c> for a module's database schema (FR-045).</summary>
internal sealed record CreateSchemaStatement(string Schema) : SqlStatement;

/// <summary>The kind of a table-level constraint (Feature 012).</summary>
internal enum ConstraintIrKind
{
    /// <summary>Composite PRIMARY KEY (single-column PK stays inline on the column).</summary>
    PrimaryKey,

    /// <summary>UNIQUE over one or more columns.</summary>
    Unique,

    /// <summary>CHECK of a <see cref="CheckCondition"/>.</summary>
    Check,

    /// <summary>Regular-expression match on a single column, a <see cref="PatternCondition"/>. PostgreSQL writes it
    /// with <c>~</c>; SQLite has no native REGEXP and omits it.</summary>
    Regex,
}

/// <summary>
/// A table-level constraint emitted into <c>CREATE TABLE</c> (Feature 012). Names are resolved (explicit
/// <c>name:</c> or a deterministic default); <paramref name="Condition"/> is what a check or a regular expression
/// holds a row to, and <see langword="null"/> for the other kinds.
/// </summary>
internal sealed record ConstraintDef(
    ConstraintIrKind Kind,
    IReadOnlyList<string> Columns,
    CheckCondition? Condition,
    string Name
)
{
    /// <summary>Whether the name was given with <c>name:</c>, and so is kept as it is.</summary>
    public bool IsNameWritten { get; init; }

    /// <summary>Whether it is the check that the size of a member gives SQLite (079), which the member says.</summary>
    public bool IsOfSize { get; init; }

    /// <summary>The one database that holds it, or <see langword="null"/> when every one does (061).</summary>
    public DatabaseName? Database { get; init; }

    public bool IsIn(DatabaseName database) => Database is null || Database == database;
}

/// <summary>A column of an index, or what a function gives for a row (101), and its order.</summary>
/// <param name="Column">The column, or null where the index is over <see cref="Expression"/>.</param>
/// <param name="Descending">Whether the greatest comes first.</param>
internal sealed record IndexColumn(string? Column, bool Descending)
{
    /// <summary>The call that the index is over, or null for a column.</summary>
    public IndexExpression? Expression { get; private init; }

    /// <summary>Whether it may be null and two nulls are one value to the index (101).</summary>
    public bool HasSameNulls { get; init; }

    /// <summary>
    /// Whether it is a column of a <c>Decimal</c>, or computes one (106), which SQLite compares by a collation of its own.
    /// </summary>
    public bool IsDecimal { get; init; }

    /// <summary>The columns of the table that it reads.</summary>
    public IEnumerable<string> ReadColumns =>
        Expression is { } expression ? expression.Columns : [Column!];

    /// <summary>The same under the names that <paramref name="name"/> gives the columns.</summary>
    public IndexColumn WithColumns(System.Func<string, string> name) =>
        Expression is { } expression
            ? this with
            {
                Expression = expression.WithColumns(name),
            }
            : this with
            {
                Column = name(Column!),
            };

    public static IndexColumn Over(IndexExpression expression, bool descending) =>
        new(null, descending) { Expression = expression };
}

/// <summary>One place of the key of an index as a database has it: a member may take more than one (101).</summary>
/// <param name="Sql">What stands there.</param>
/// <param name="Column">The column, or null for an expression.</param>
/// <param name="Descending">Whether the greatest comes first.</param>
internal sealed record IndexKeyPart(string Sql, string? Column, bool Descending)
{
    /// <summary>What a message shows for it: the call as GoodbQL writes it, where it stands by itself.</summary>
    public string Shown { get; init; } = Sql;
}

/// <summary>A call of a function over columns of one table, which an index holds (101, 105).</summary>
/// <param name="Sql">The call, over columns without an alias.</param>
/// <param name="Written">
/// The call as GoodbQL writes it in the module of the entity, with <c>std.</c> where it is of the language, so that it is
/// told from one of the module.
/// </param>
/// <param name="Columns">The columns that it reads.</param>
internal sealed record IndexExpression(SqlExpr Sql, string Written, EquatableArray<string> Columns)
{
    /// <summary>Whether it is what an <c>extension</c> computes (106), and not one call.</summary>
    public bool IsComputed { get; init; }

    /// <summary>The same call over the columns under the names that <paramref name="name"/> gives them.</summary>
    public IndexExpression WithColumns(System.Func<string, string> name) =>
        this with
        {
            Sql = new SqlRewriter(x => x with { Column = name(x.Column) })
            {
                ReplacesColumnsOfNoSource = true,
            }.Rewrite(Sql),
            Columns = new EquatableArray<string>([.. Columns.Select(name)]),
        };
}

/// <summary>An index of a table (063), which is no constraint: nothing relies on it as a key.</summary>
/// <param name="Name">Its name in PostgreSQL; SQLite may qualify it, as it does the table.</param>
/// <param name="Columns">The key of the index, in order.</param>
/// <param name="IsUnique">Whether no two rows that the condition takes share the key.</param>
/// <param name="Condition">The rows that are in it, or null for all.</param>
internal sealed record IndexDef(
    string Name,
    EquatableArray<IndexColumn> Columns,
    bool IsUnique,
    CheckCondition? Condition
)
{
    /// <summary>Whether the name was given with <c>name:</c>, and so is kept as it is.</summary>
    public bool IsNameWritten { get; init; }

    /// <summary>
    /// Whether the name is the whole one on SQLite too, without the module: one that is written, and one that is derived
    /// from a computed member (106), which a migration has written.
    /// </summary>
    public bool IsNameWhole { get; init; }

    /// <summary>Whether two nulls are one value to it (101).</summary>
    public bool AreNullsSame { get; init; }

    /// <summary>Whether PostgreSQL alone has it (<c>@postgres::index</c>).</summary>
    public bool IsPostgreSqlOnly { get; init; }

    /// <summary>The access method of <c>using:</c>, or null for that of the database.</summary>
    public IndexAccessMethod? Method { get; init; }

    /// <summary>The columns of <c>include:</c>.</summary>
    public EquatableArray<string> Include { get; init; } = new([]);

    /// <summary>
    /// The period that no two rows of the index share a moment of (108), whose columns stand last in the key; null for an
    /// index of any other kind. PostgreSQL has one of these as a constraint of the table.
    /// </summary>
    public PeriodDef? Period { get; init; }
}

/// <summary>A period of a row: from the start on, and before the end (108) or up to it (115).</summary>
/// <param name="Range">The function of PostgreSQL that makes a range of the two columns.</param>
/// <param name="Start">The column of the start.</param>
/// <param name="End">The column of the end, whose null is no end.</param>
/// <param name="IncludesEnd">Whether the end belongs to the period.</param>
internal sealed record PeriodDef(RangeFunction Range, string Start, string End, bool IncludesEnd);

/// <summary>Creates an index of a table that is there.</summary>
/// <param name="Table">The table.</param>
/// <param name="Index">The index.</param>
/// <param name="IfNotExists">Whether an index of that name that is there is left as it is.</param>
internal sealed record CreateIndexStatement(TableRef Table, IndexDef Index, bool IfNotExists)
    : SqlStatement;

/// <summary>A column of a foreign key and the column of the key that it holds.</summary>
internal sealed record ForeignKeyColumn(string Column, string Referenced);

/// <summary>A foreign key, with its delete rule and when it is checked (024, 040, 048, 084, 097).</summary>
internal sealed record ForeignKeyDef(
    string Name,
    EquatableArray<ForeignKeyColumn> Columns,
    TableRef References
)
{
    /// <summary>What the database does when the row referred to is deleted (048, 084).</summary>
    public ForeignKeyDeleteRule DeleteRule { get; init; }

    /// <summary>When the database checks it (097).</summary>
    public ForeignKeyCheckTime CheckTime { get; init; }

    /// <summary>Whether the schema gives the name, so that two of one name are two keys and never one.</summary>
    public bool IsNameWritten { get; init; }

    /// <summary>
    /// The columns set to <c>NULL</c> by <c>ON DELETE SET NULL (…)</c> on PostgreSQL 15+ when a reference shares
    /// columns of its owner (084); empty for plain <c>ON DELETE SET NULL</c> or any other rule.
    /// </summary>
    public EquatableArray<string> SetNullColumns { get; init; }
}

/// <summary>
/// Adds the foreign keys of a table once every table exists (024). Renders to nothing for a dialect that declares
/// them in <c>CREATE TABLE</c>, or without keys.
/// </summary>
internal sealed record AddForeignKeysStatement(
    TableRef Table,
    IReadOnlyList<ForeignKeyDef> ForeignKeys
) : SqlStatement;

/// <summary>
/// Returns a row when the table exists, for a dialect that adds foreign keys after creating tables; renders to
/// nothing for the others.
/// </summary>
internal sealed record TableExistsStatement(TableRef Table) : SqlStatement;

/// <summary>
/// Turns on the row level security of a new table and creates its policy (041). Renders to nothing for a dialect
/// without policies.
/// </summary>
internal sealed record AddPolicyStatement(TableRef Table, EquatableArray<PolicyDef> Policies)
    : SqlStatement;

/// <summary>A <c>CREATE TABLE IF NOT EXISTS</c> with column definitions and optional table-level
/// constraints (FR-020/FR-045; constraints from Feature 012).</summary>
internal sealed record CreateTableStatement(
    TableRef Table,
    IReadOnlyList<ColumnDef> Columns,
    IReadOnlyList<ConstraintDef>? TableConstraints = null,
    IReadOnlyList<ForeignKeyDef>? ForeignKeys = null,
    // The entity that the table holds, as module.Entity, which the schema snapshot records.
    string? Entity = null,
    // Of another project (049): nothing creates, alters or drops it, and it is there for what refers to it.
    bool IsExternal = false
) : SqlStatement
{
    /// <summary>The policies of the table (041): that of every role first, then those of roles (065).</summary>
    public EquatableArray<PolicyDef> Policies { get; init; } = new([]);

    /// <summary>The indexes of the table (063), which are created after it.</summary>
    public IReadOnlyList<IndexDef> Indexes { get; init; } = [];
}

/// <summary>A LIMIT/OFFSET value: an integer literal or a positional parameter.</summary>
/// <param name="IsParameter">Whether the value is bound.</param>
/// <param name="ParameterIndex">The bind number of a bound value.</param>
/// <param name="Literal">The value when it is not bound.</param>
/// <param name="Guards">The parameters whose presence makes it part of the command; empty when it always is.</param>
internal sealed record SqlLimit(
    bool IsParameter,
    int ParameterIndex,
    int Literal,
    IReadOnlyList<string> Guards
);

// ---------------------------------------------------------------------------------------------------
// Relational / expression IR (009 P-B, 026). A query is a SelectBlock, which may be the source of rows of
// another one; a query over one table without an alias writes its columns bare. Like the rest of the IR,
// names are resolved and no dialect lexical choice is baked in — the renderer spells joins, qualified
// columns, and operators per dialect.
// ---------------------------------------------------------------------------------------------------

/// <summary>What the <c>FROM</c> of a block, or a join of it, reads rows from, and the name its columns have.</summary>
internal abstract record RowSource(string? Alias);

/// <summary>A table. Without an alias its columns are written bare, which only a block over one table can do.</summary>
internal sealed record TableSource(TableRef Table, string? Alias) : RowSource(Alias);

/// <summary>One row with no table, for a query without <c>from</c> (042, 056).</summary>
internal sealed record SingleRowSource() : RowSource(AliasName)
{
    public const string AliasName = "__one";

    public static SingleRowSource Instance { get; } = new();
}

/// <summary>A block as a source of rows: a derived table.</summary>
/// <param name="Block">The rows.</param>
/// <param name="Name">The name they have.</param>
/// <param name="IsMaterialized">Whether the database has to compute them once, before the block reads them.</param>
internal sealed record BlockSource(SelectBlock Block, string Name, bool IsMaterialized = false)
    : RowSource(Name)
{
    /// <summary>Whether the one aggregate that the block around selects is all that reads the rows.</summary>
    public bool IsReadByAggregateAlone { get; init; }
}

/// <summary>The rows of several blocks, one after another and equal ones included (098): <c>UNION ALL</c>.</summary>
/// <param name="Blocks">
/// The blocks, each with an <see cref="ExpressionItem"/> for each of <paramref name="Columns"/>, in their order.
/// </param>
/// <param name="Name">The name that the rows have.</param>
/// <param name="Columns">The columns of the rows. An item of another type is converted to that of its column.</param>
internal sealed record CombinedSource(
    EquatableArray<SelectBlock> Blocks,
    string Name,
    EquatableArray<CombinedColumn> Columns
) : RowSource(Name);

/// <summary>The rows that the statement holds (107), read by the name that they have here.</summary>
/// <param name="Rows">The name of the <see cref="HeldBlock"/>.</param>
/// <param name="Name">The name that the rows have.</param>
internal sealed record HeldSource(string Rows, string Name) : RowSource(Name);

/// <summary>
/// The rows that a row of a loop holds in one value (107), a <see cref="PackedRowsExpr"/>, read by the name that they have here.
/// </summary>
/// <param name="Value">The column that has the value.</param>
/// <param name="Name">The name that the rows have.</param>
/// <param name="Columns">Their columns, in the order of the value.</param>
internal sealed record PackedSource(
    ColumnExpr Value,
    string Name,
    EquatableArray<CombinedColumn> Columns
) : RowSource(Name);

/// <summary>A column of the rows of several blocks (098), and what its values are kept as.</summary>
internal sealed record CombinedColumn(string Name, StoredType Stored);

/// <summary>The kind of join.</summary>
internal enum JoinKind
{
    /// <summary><c>INNER JOIN</c>.</summary>
    Inner,

    /// <summary><c>LEFT JOIN</c> (the default for to-one navigation — an absent ref yields nulls).</summary>
    Left,
}

/// <summary>An expression over qualified columns / bound parameters (select-items, join ON, WHERE).</summary>
internal abstract record SqlExpr;

/// <summary>A column, qualified by the alias of its source when there is one.</summary>
internal sealed record ColumnExpr(string? Alias, string Column, StoredType Stored) : SqlExpr
{
    public GoodbType Type => Stored.Value;

    /// <summary>The PostgreSQL type of the column, or null for that of its value type (044).</summary>
    public DatabaseColumnType? ColumnType => Stored.Column;

    /// <summary>What it is in the key of its table, whose index a comparison keeps (044).</summary>
    public KeyStanding Key { get; init; }
}

/// <summary>All the rows of a block in one value (107), which a <see cref="PackedSource"/> reads.</summary>
/// <param name="Columns">The columns of a row, in order.</param>
internal sealed record PackedRowsExpr(EquatableArray<ColumnExpr> Columns) : SqlExpr;

/// <summary>
/// Always true. It reads a column of a row around, so that a query which reads nothing else of it is made again for each (107).
/// </summary>
internal sealed record ReadsRowExpr(ColumnExpr Column) : SqlExpr;

/// <summary>The one value that the statement holds under <paramref name="Rows"/> (107), the same wherever it is read.</summary>
internal sealed record HeldValueExpr(string Rows, StoredType Stored) : SqlExpr
{
    /// <summary>The column of the one row that is held.</summary>
    public const string Column = "v";
}

/// <summary>
/// The value of one column of <see cref="InsertStatement.Rows"/>, in the item that the row is written from (055).
/// </summary>
internal sealed record RowValueExpr(int Column, StoredType Stored) : SqlExpr;

/// <summary>The lists that an insert writes a row for each item of (055).</summary>
/// <param name="Binds">The one-based parameter of each column, in the order of the columns.</param>
internal sealed record InsertedRows(EquatableArray<int> Binds);

/// <summary>A check or partial-index condition embedded directly in a <c>WHERE</c> clause (080).</summary>
internal sealed record CheckConditionExpr(CheckCondition Condition) : SqlExpr;

/// <summary>A one-based positional bound parameter of type <paramref name="Type"/>.</summary>
internal sealed record ParamExpr(int Index, GoodbType Type) : SqlExpr;

/// <summary>A literal that is part of the text, which only a <c>check</c> definition has.</summary>
internal sealed record LiteralExpr(LiteralKind Kind, string Text) : SqlExpr;

/// <summary>NULL, which a statement writes for a value that is missing (052).</summary>
internal sealed record NullExpr : SqlExpr;

/// <summary>
/// A constant of a statement that is written in it, and not bound as the others are: one of the body of a computed
/// member (106), which has to be the same expression wherever the member is read, as in an index over it.
/// </summary>
/// <param name="Input">The constant.</param>
/// <param name="Type">The type that it would be bound as.</param>
internal sealed record WrittenValueExpr(ConstantInput Input, GoodbType Type) : SqlExpr;

/// <summary>An instant written in a <c>check</c> definition.</summary>
internal sealed record InstantExpr(long UtcTicks) : SqlExpr;

/// <summary>A date and time without a zone written in a <c>check</c> definition.</summary>
internal sealed record WallClockExpr(long Ticks) : SqlExpr;

/// <summary>
/// <c>now()</c>: the clock of the database, the same all through a statement. PostgreSQL gives the instant at which
/// the transaction began, SQLite that of the statement.
/// </summary>
internal sealed record NowExpr : SqlExpr;

/// <summary>
/// The value that a session holds under <paramref name="Setting"/>, as the database reads it in a policy (041). Only a
/// database with settings writes it; a statement of a unit binds the value instead.
/// </summary>
internal sealed record SessionExpr(string Setting, GoodbType Type) : SqlExpr;

/// <summary>
/// That there is a row of the owner that this row of a table of a collection is of (048). Read inside a policy, it is
/// asked under the policy of the owner, so that it holds for the rows that the session can see alone.
/// </summary>
internal sealed record OwnerRowExpr(
    TableRef Owner,
    TableRef Items,
    EquatableArray<ForeignKeyColumn> Columns
) : SqlExpr;

/// <summary>
/// The row level security of a table (041): one policy, which <paramref name="Condition"/> holds every read and write
/// to. <paramref name="HoldsEverywhere"/> says that a database without policies must refuse the table.
/// </summary>
internal sealed record PolicyDef(string Name, SqlExpr Condition, bool HoldsEverywhere)
{
    /// <summary>Whether its condition reads a value of the session.</summary>
    public bool ReadsValues { get; init; }

    /// <summary>The roles it is for, sorted; none for the policy of every role (065).</summary>
    public EquatableArray<RoleName> Roles { get; init; } = new([]);

    /// <summary>Whether it is for some roles only.</summary>
    public bool IsOfRoles => Roles.Count > 0;

    /// <summary>The one command that it is for; null for every command (069).</summary>
    public PolicyCommand? Command { get; init; }

    /// <summary>Whether the table has <c>FORCE ROW LEVEL SECURITY</c> so its owner is held too (082).</summary>
    public bool IsForced { get; init; }
}

/// <summary>The number one, as a value of <paramref name="Type"/>.</summary>
internal sealed record OneExpr(GoodbType Type) : SqlExpr;

/// <summary>A date written in a check, or as the day of an <see cref="InstantOfPlaceExpr"/>.</summary>
internal sealed record DateExpr(System.DateTime Date) : SqlExpr;

/// <summary>A time of day written in a check, or as the time of an <see cref="InstantOfPlaceExpr"/>.</summary>
internal sealed record TimeExpr(long Ticks) : SqlExpr;

/// <summary>A comparison of two operands of type <paramref name="Type"/>.</summary>
internal sealed record ComparisonExpr(
    SqlExpr Left,
    ComparisonOperator Operator,
    SqlExpr Right,
    GoodbType Type
) : SqlExpr;

internal sealed record LogicalExpr(LogicalOperator Operator, SqlExpr Left, SqlExpr Right) : SqlExpr;

internal sealed record NotExpr(SqlExpr Operand) : SqlExpr;

/// <summary>A condition of <c>WHERE</c> that applies only when every parameter in <paramref name="Guards"/> was supplied.</summary>
internal sealed record ConditionalExpr(SqlExpr Condition, EquatableArray<string> Guards) : SqlExpr;

/// <summary>
/// Conditions of which one is enough (102), some of them a <see cref="ConditionalExpr"/>. It is one of the conditions of a
/// clause, alone or joined by AND as in the filter of an aggregate, and an operand of nothing else: where none of its own is
/// there, neither is it.
/// </summary>
internal sealed record AnyOfExpr(EquatableArray<SqlExpr> Conditions) : SqlExpr
{
    /// <summary>Those that are always there.</summary>
    public IEnumerable<SqlExpr> Always => Conditions.Where(x => x is not ConditionalExpr);

    /// <summary>Those that a missing parameter leaves out.</summary>
    public IEnumerable<ConditionalExpr> Omissible => Conditions.OfType<ConditionalExpr>();
}

/// <summary><c>IN</c> over values fixed by the unit; an empty list matches nothing.</summary>
internal sealed record InExpr(
    SqlExpr Operand,
    EquatableArray<SqlExpr> Items,
    bool Negated,
    GoodbType Type
) : SqlExpr;

/// <summary><c>IN</c> over a list bound as one parameter, so the text does not depend on its length.</summary>
internal sealed record InListExpr(SqlExpr Operand, ParamExpr List, bool Negated, GoodbType Type)
    : SqlExpr;

/// <summary>
/// Whether the joined sources, which are correlated with the row of the enclosing statement, meet every condition.
/// </summary>
internal sealed record ExistsExpr(
    EquatableArray<SqlJoinClause> Joins,
    EquatableArray<SqlExpr> Conditions
) : SqlExpr;

/// <summary>Parentheses the author wrote.</summary>
internal sealed record GroupExpr(SqlExpr Inner) : SqlExpr;

internal sealed record IsNullExpr(SqlExpr Operand, bool Negated) : SqlExpr;

/// <summary>
/// Whether a column has a value or both are missing, as a unique index whose nulls are the same (101) holds two rows for
/// one, and written so that the database finds the row by that index.
/// </summary>
internal sealed record SameKeyValueExpr(ColumnExpr Column, SqlExpr Value) : SqlExpr;

/// <summary>
/// Arithmetic between two numbers already of <paramref name="Type"/>, the type of its result, or of a date
/// (<see cref="IsOfDays"/>).
/// </summary>
internal sealed record ArithmeticExpr(
    SqlExpr Left,
    ArithmeticOperator Operator,
    SqlExpr Right,
    GoodbType Type
) : SqlExpr
{
    /// <summary>
    /// Whether the left side is a date (117): with a number of days on the right the result is a <c>Date</c>, and with
    /// another date the <c>Int</c> of the days between.
    /// </summary>
    public bool IsOfDays { get; init; }

    /// <summary>
    /// What the right side counts where the left one is an instant (126), which the result is too; null for numbers and days.
    /// </summary>
    public DurationUnit? Unit { get; init; }

    /// <summary>
    /// Whether a schema may hold the sum of an instant, in a check or in an index, so that it has to be one that never
    /// changes to the database.
    /// </summary>
    public bool IsHeldBySchema { get; init; }
}

/// <summary>A unit of a duration (126), as the seconds that one of it has.</summary>
internal enum DurationUnit
{
    Second = 1,
    Minute = 60,
    Hour = 3600,
}

/// <summary>Unary minus.</summary>
internal sealed record NegateExpr(SqlExpr Operand, GoodbType Type) : SqlExpr;

/// <summary><c>&amp;</c> or <c>|</c> of two whole numbers, which only a <c>check</c> holds.</summary>
internal sealed record BitExpr(SqlExpr Left, BitOperator Operator, SqlExpr Right) : SqlExpr;

/// <summary><c>~</c> of a whole number, which only a <c>check</c> holds.</summary>
internal sealed record ComplementExpr(SqlExpr Operand) : SqlExpr;

/// <summary>A number of type <paramref name="From"/> used as one of type <paramref name="To"/>.</summary>
internal sealed record CastExpr(SqlExpr Operand, GoodbType From, GoodbType To) : SqlExpr;

/// <summary>
/// A value of type <paramref name="From"/> as its text, or a text as the value of type <paramref name="To"/> that it
/// writes, NULL where it writes none (092). One of the two types is a <c>String</c>.
/// </summary>
internal sealed record TextCastExpr(SqlExpr Operand, GoodbType From, GoodbType To) : SqlExpr
{
    /// <summary>Whether it reads a text, which may write no value.</summary>
    public bool ReadsText => From == GoodbType.String;
}

/// <summary>What <c>+=</c>, <c>-=</c> and <c>[key] =</c> do to the column of a collection of values (037).</summary>
internal enum CollectionOperation
{
    /// <summary>Adds what a <c>Set</c> does not hold.</summary>
    Union,

    /// <summary>Appends to a <c>List</c> or a <c>Bag</c>.</summary>
    Concat,

    /// <summary>Removes every item that is equal to one of the operand.</summary>
    Except,

    /// <summary>Sets one item of a <c>Map</c>.</summary>
    Put,

    /// <summary>Removes one item of a <c>Map</c>.</summary>
    RemoveKey,
}

/// <summary>What is asked of a collection of values (037).</summary>
internal enum CollectionQuestion
{
    Contains,
    ContainsKey,
    Count,
}

/// <summary>A question about the column of a collection of values.</summary>
/// <param name="Question">What is asked.</param>
/// <param name="Column">The stored collection.</param>
/// <param name="Sought">The value or the key sought; null for <c>Count</c>.</param>
/// <param name="Type">The type of the column.</param>
internal sealed record CollectionQuestionExpr(
    CollectionQuestion Question,
    SqlExpr Column,
    SqlExpr? Sought,
    GoodbType Type
) : SqlExpr;

/// <summary>
/// The value of one key of the column of a <c>Map</c> of values (047), NULL where the map has no such key.
/// </summary>
/// <param name="Map">The stored map.</param>
/// <param name="Key">The key, as the text that names it.</param>
/// <param name="Type">The type of the column.</param>
internal sealed record MapItemExpr(SqlExpr Map, SqlExpr Key, GoodbType Type) : SqlExpr;

/// <summary>
/// A typed optional value read along <paramref name="Keys"/> inside a <c>Json</c> document (089), NULL when absent,
/// not an object on the path, JSON null, of another type, or out of range for <paramref name="Type"/>.
/// </summary>
/// <param name="Document">The stored <c>Json</c> expression.</param>
/// <param name="Keys">The non-empty chain of object keys.</param>
/// <param name="Kind">The supported JSON target kind.</param>
/// <param name="Type">The target value type.</param>
internal sealed record JsonValueExpr(
    SqlExpr Document,
    EquatableArray<string> Keys,
    JsonValueKind Kind,
    GoodbType Type
) : SqlExpr;

/// <summary>A value as the text that names it as a key of a stored <c>Map</c> (047).</summary>
/// <param name="Value">The value.</param>
/// <param name="Type">The type of the keys.</param>
internal sealed record KeyTextExpr(SqlExpr Value, GoodbType Type) : SqlExpr;

/// <summary>The column of a collection of values as a statement leaves it.</summary>
/// <param name="Operation">What is done.</param>
/// <param name="Column">The stored collection.</param>
/// <param name="Operand">The values added or removed, or the key.</param>
/// <param name="Value">The value put at the key; null for the other operations.</param>
/// <param name="Type">The type of the column.</param>
internal sealed record CollectionChangeExpr(
    CollectionOperation Operation,
    SqlExpr Column,
    SqlExpr Operand,
    SqlExpr? Value,
    GoodbType Type
) : SqlExpr;

/// <summary>
/// A collection of values as one JSON text, which is how it travels as an element of a collection of entities: the
/// arrays of PostgreSQL that differ in length make no array of arrays (037).
/// </summary>
internal sealed record CollectionTextExpr(SqlExpr Operand, GoodbType Type) : SqlExpr;

/// <summary>
/// A whole number of type <paramref name="From"/> where it is compared as <paramref name="To"/>, a type whose values
/// it cannot all be told from without being told how. <paramref name="IsComputed"/> says whether it, or what it is
/// compared with, is computed by the database.
/// </summary>
internal sealed record ComparedWholeExpr(
    SqlExpr Operand,
    GoodbType From,
    GoodbType To,
    bool IsComputed
) : SqlExpr;

/// <summary>
/// A computed <c>Decimal</c> that leaves the statement, stored or returned: rounded, when it has to be, to the 28
/// digits that a <c>decimal</c> holds.
/// </summary>
internal sealed record FitExpr(SqlExpr Operand) : SqlExpr;

/// <summary>
/// A computed number kept within the range of a <c>Byte</c>, where the database holds a wider one. It is the whole
/// value of an assignment, never an operand, so it is written without parentheses.
/// </summary>
internal sealed record ByteRangeExpr(SqlExpr Operand) : SqlExpr;

/// <summary>Two texts, one after the other.</summary>
internal sealed record ConcatExpr(SqlExpr Left, SqlExpr Right) : SqlExpr;

/// <summary>The text functions of the language.</summary>
internal enum TextFunction
{
    Contains,
    StartsWith,
    EndsWith,
    ToLower,
    ToUpper,
    Trim,
    Length,

    /// <summary>The bytes of a <c>Bytes</c> (054), which is no number of characters.</summary>
    ByteLength,
}

/// <summary>A function of <paramref name="Text"/>, with the text it looks for if it looks for one.</summary>
internal sealed record TextFunctionExpr(
    TextFunction Function,
    SqlExpr Text,
    SqlExpr? Argument = null
) : SqlExpr;

/// <summary>What a <c>LocalDateTime</c> is made of, and a <c>Date</c> (093).</summary>
internal enum MomentPart
{
    Date,
    Time,
    Year,
    Month,
    Day,
    Hour,
}

/// <summary>A part of a <c>LocalDateTime</c> or of a <c>Date</c> (093).</summary>
internal sealed record MomentPartExpr(SqlExpr Moment, MomentPart Part) : SqlExpr;

/// <summary>What the clocks of a time zone show at an instant (093).</summary>
/// <param name="Instant">The instant.</param>
/// <param name="Zone">The name of the zone.</param>
/// <param name="IsZoneJudged">
/// Whether the name is judged before the statement is sent, at build time or by generated code. One that is not, as a
/// column, is guarded in the SQL where the database would read another text than a name.
/// </param>
internal sealed record InZoneExpr(SqlExpr Instant, SqlExpr Zone, bool IsZoneJudged) : SqlExpr;

/// <summary>
/// The instant at which the clocks of a time zone show a date and a time (109). One that they never show, or show twice,
/// is the later of the two instants that the offsets before and after the change give.
/// </summary>
/// <param name="Day">The date.</param>
/// <param name="Time">The time of day.</param>
/// <param name="Zone">The name of the zone.</param>
/// <param name="IsZoneJudged">As that of an <see cref="InZoneExpr"/>.</param>
internal sealed record InstantOfPlaceExpr(
    SqlExpr Day,
    SqlExpr Time,
    SqlExpr Zone,
    bool IsZoneJudged
) : SqlExpr;

/// <summary>
/// The instant at which the day <paramref name="Days"/> after <paramref name="Day"/> begins in UTC (093), in the form
/// that a column of instants is stored in. It is never missing where the day is not.
/// </summary>
internal sealed record UtcMidnightExpr(SqlExpr Day, int Days) : SqlExpr;

/// <summary>Whether a text matches a pattern written in the unit, which is therefore part of the SQL.</summary>
internal sealed record LikeExpr(SqlExpr Text, LikePattern Pattern) : SqlExpr;

/// <summary><c>CASE WHEN condition THEN then ELSE otherwise END</c>.</summary>
internal sealed record CaseExpr(SqlExpr Condition, SqlExpr Then, SqlExpr Otherwise) : SqlExpr;

/// <summary><c>COALESCE(value, fallback)</c>, and the type of what it is, which a literal on a side does not say.</summary>
internal sealed record CoalesceExpr(SqlExpr Value, SqlExpr Fallback, GoodbType Type) : SqlExpr;

/// <summary>A call of a function of the database (042); the renderer writes the name it has there.</summary>
internal sealed record DatabaseCallExpr(
    DatabaseFunction Function,
    EquatableArray<SqlExpr> Arguments
) : SqlExpr;

/// <summary>The position an insert computes, where a condition compares the column with it.</summary>
internal sealed record NextPositionExpr(NextPositionValue Next) : SqlExpr;

/// <summary>What the schema fills a column with, where a condition compares that column with it.</summary>
internal sealed record FilledExpr(string Literal) : SqlExpr;

/// <summary>A value where every guard column is present, and NULL where any guard is missing.</summary>
internal sealed record GuardedExpr(EquatableArray<SqlExpr> Guards, SqlExpr Value) : SqlExpr
{
    public GuardedExpr(SqlExpr guard, SqlExpr value)
        : this(new EquatableArray<SqlExpr>([guard]), value) { }
}

/// <summary>What is added, in order, to the rows of the source of a block.</summary>
internal abstract record SqlJoinClause;

/// <summary>A JOIN onto a source with an ON predicate.</summary>
internal sealed record SqlJoin(TableSource Target, JoinKind Kind, SqlExpr On) : SqlJoinClause;

/// <summary>
/// A value computed once for each row, which what follows reads as the column <paramref name="Name"/> of
/// <paramref name="Alias"/> (026).
/// </summary>
internal sealed record ComputeJoin(string Alias, string Name, SqlExpr Value) : SqlJoinClause
{
    /// <summary>The conditions written before the value, which is computed only for the rows they keep.</summary>
    public EquatableArray<SqlExpr> After { get; init; } = [];

    /// <summary>
    /// The columns that tell the rows apart, for a value that reads none of them and may be another one for each (103):
    /// PostgreSQL computes it once for all the rows that it finds no difference between.
    /// </summary>
    public EquatableArray<ColumnExpr> PerRowOf { get; init; } = [];

    /// <summary>
    /// The columns that tell apart the rows of the queries around, for a value of an inner one that may be another for each
    /// (103): a database computes once the inner query that reads nothing of them.
    /// </summary>
    public EquatableArray<ColumnExpr> PerRowAround { get; init; } = [];
}

/// <summary>What a SELECT returns, in ordinal order.</summary>
internal abstract record SqlSelectItem;

/// <summary>One ordinal: an expression with an optional output alias.</summary>
internal sealed record ExpressionItem(SqlExpr Expr, string? Alias = null) : SqlSelectItem
{
    /// <summary>
    /// The type of the value. A <c>distinct</c> tells rows apart by it, and SQLite sends a column of a collection in
    /// JSON as it says (054). Null where it is not known, as for the key of a reference in a whole row.
    /// </summary>
    public GoodbType? ValueType { get; init; }

    /// <summary>In a block of a <see cref="CombinedSource"/>, what the column is kept as, which the value is converted to.</summary>
    public StoredType? Converted { get; init; }
}

/// <summary>
/// An ORDER BY term over an expression of type <paramref name="Type"/>. <paramref name="CanBeNull"/> says whether a row
/// may have no value for it, which a dialect needs in order to place those rows (016 FR-027).
/// </summary>
internal sealed record SqlOrderExpr(SqlExpr Expr, bool Descending, GoodbType Type, bool CanBeNull);

/// <summary>
/// The rows that belong to the current row, aggregated column by column (018): each item of <paramref name="Rows"/>
/// is one column. It takes one ordinal of the result per column; what each ordinal holds is agreed between a
/// dialect's renderer and its provider's <c>ICollectionReader</c> (<c>specs/018-typed-collections/spec.md</c>,
/// "Transport contract").
/// </summary>
/// <param name="Rows">The block that reads the elements, correlated with the current row.</param>
/// <param name="Alias">The name the collection has in the statement around it.</param>
internal sealed record CollectionItem(SelectBlock Rows, string Alias) : SqlSelectItem
{
    public EquatableArray<SqlExpr> Columns { get; } =
    [.. Rows.Items.Select(x => ((ExpressionItem)x).Expr)];
}

/// <summary>One grouping key of a <c>GROUP BY</c> clause, with its GoodbQL type so dialects apply equality collation (087).</summary>
internal sealed record SqlGroupExpr(SqlExpr Expr, GoodbType Type);

/// <summary>One part of a composite <c>COUNT(DISTINCT …)</c> expression paired with its GoodbQL type (087).</summary>
internal sealed record SqlDistinctPart(SqlExpr Expr, GoodbType Type);

/// <summary>
/// A SELECT, and a source of rows for another one: a <c>FROM</c>, joins, items, a conjunctive WHERE, optional GROUP BY
/// and HAVING, ORDER BY and a page. Every query is one of these, and so is what a query in parentheses reads.
/// </summary>
internal sealed record SelectBlock(RowSource From, EquatableArray<SqlSelectItem> Items)
    : SqlStatement
{
    public EquatableArray<SqlJoinClause> Joins { get; init; } = [];

    public EquatableArray<SqlExpr> Where { get; init; } = [];

    public EquatableArray<SqlGroupExpr> GroupBy { get; init; } = [];

    /// <summary>The GoodbQL group alias of this block's <c>GROUP BY</c>, or <see langword="null"/> when ungrouped (087).</summary>
    public string? GroupAlias { get; init; }

    public EquatableArray<SqlExpr> Having { get; init; } = [];

    public EquatableArray<SqlOrderExpr> OrderBy { get; init; } = [];

    public SqlLimit? Take { get; init; }

    public SqlLimit? Skip { get; init; }

    /// <summary>
    /// Whether <see cref="OrderBy"/> leaves no two rows equal, as the order of a <c>List</c> does (030), so that each
    /// column of a collection can be aggregated in it by itself.
    /// </summary>
    public bool IsOrderTotal { get; init; }

    /// <summary>Whether equal rows are returned once.</summary>
    public bool Distinct { get; init; }

    /// <summary>The locks on the rows that the block reads, until the transaction ends (059, 121), in their order.</summary>
    public EquatableArray<SqlRowLock> Locks { get; init; }

    /// <summary>
    /// What the statement computes once, before anything reads it (107), each after those that it reads. Only the block of a
    /// whole statement has any: inside another block, SQLite computes it again for each place.
    /// </summary>
    public EquatableArray<HeldBlock> Held { get; init; } = [];
}

/// <summary>Rows that a statement computes once (107), by the name that <see cref="HeldValueExpr"/> and <see cref="HeldSource"/> read.</summary>
internal sealed record HeldBlock(string Name, SelectBlock Block)
{
    /// <summary>The value that is held, which a <see cref="HeldValueExpr"/> reads; null where rows are.</summary>
    public SqlExpr? Value =>
        Block is { From: SingleRowSource, Items: { Count: 1 } items }
        && items[0] is ExpressionItem { Alias: HeldValueExpr.Column } item
            ? item.Expr
            : null;

    public static HeldBlock OfValue(string name, SqlExpr value) =>
        new(
            name,
            new SelectBlock(
                SingleRowSource.Instance,
                [new ExpressionItem(value, HeldValueExpr.Column)]
            )
        );
}

/// <summary>The one value of a block of one row and one column.</summary>
internal sealed record ScalarExpr(SelectBlock Block) : SqlExpr;

/// <summary>Whether a block has a row.</summary>
internal sealed record ExistsBlockExpr(SelectBlock Block, bool Negated) : SqlExpr;

/// <summary>The aggregate functions of the language.</summary>
internal enum AggregateFunction
{
    Count,
    Any,
    All,
    Sum,
    Average,
    Min,
    Max,
}

/// <summary>
/// An aggregate of the rows of its block. <paramref name="Value"/> is null for row-counting functions
/// (<see cref="AggregateFunction.Count"/> without a distinct expression, <see cref="AggregateFunction.Any"/>, and
/// <see cref="AggregateFunction.All"/>); <paramref name="ValueType"/> is what is aggregated and <paramref name="Type"/>
/// what comes of it.
/// </summary>
/// <remarks>
/// <para>
/// Invariants: <see cref="AggregateFunction.All"/> carries <c>Value = null</c> with <see cref="Filter"/> holding the
/// negated condition (<c>NotTrueExpr</c>, conjoined with any group query <c>where</c>) so dialect renderers emit
/// <c>count(*) FILTER (WHERE …) = 0</c>.
/// </para>
/// <para>
/// When <see cref="IsDistinct"/> is true (<see cref="AggregateFunction.Count"/> only), either <paramref name="Value"/>
/// holds the single distinct expression (with <see cref="DistinctIncludesNull"/> marking nullable expressions) or
/// <see cref="DistinctParts"/> holds two or more composite/shape parts with <c>Value = null</c>.
/// </para>
/// </remarks>
internal sealed record AggregateExpr(
    AggregateFunction Function,
    SqlExpr? Value,
    GoodbType ValueType,
    GoodbType Type
) : SqlExpr
{
    /// <summary>Optional <c>FILTER (WHERE …)</c> predicate applied to rows of a group (087).</summary>
    public SqlExpr? Filter { get; init; }

    /// <summary>Whether distinct values are aggregated (<c>COUNT(DISTINCT …)</c>, 087).</summary>
    public bool IsDistinct { get; init; }

    /// <summary>
    /// Whether a single-column <c>COUNT(DISTINCT …)</c> may contain NULL and must count NULL as one distinct value,
    /// matching <c>SELECT DISTINCT</c> (026 / 087).
    /// </summary>
    public bool DistinctIncludesNull { get; init; }

    /// <summary>Columns of a composite reference key or shape when <see cref="IsDistinct"/> is true (087).</summary>
    public EquatableArray<SqlDistinctPart> DistinctParts { get; init; } = [];

    /// <summary>Group alias whose rows this aggregate summarizes, when created over a <c>group … into</c> (087).</summary>
    public string? GroupAlias { get; init; }

    /// <summary>
    /// The same aggregate as a value of <paramref name="asked"/>, where that is what a database computes it in, so that it
    /// is not made <see cref="Type"/> first, which is narrower; or null.
    /// </summary>
    public AggregateExpr? ComputedAs(GoodbType asked) =>
        IsComputedAs(asked) ? this with { Type = asked } : null;

    private bool IsComputedAs(GoodbType asked) =>
        (Function, ValueType.Name, asked.Name) switch
        {
            (AggregateFunction.Count, _, "Long") => true,
            (AggregateFunction.Sum, "Byte" or "Short" or "Int", "Long") => true,
            (AggregateFunction.Sum, "Long", "Decimal") => true,
            (AggregateFunction.Sum or AggregateFunction.Average, "Float", "Double") => true,
            _ => false,
        };
}

/// <summary>A condition that is false or unknown.</summary>
internal sealed record NotTrueExpr(SqlExpr Condition) : SqlExpr;

/// <summary>The place of a row in the order of its block, which a collection is aggregated by.</summary>
internal sealed record RowNumberExpr(EquatableArray<SqlOrderExpr> OrderBy) : SqlExpr
{
    /// <summary>The keys whose rows are numbered apart (094); empty where all the rows of the block are numbered.</summary>
    public EquatableArray<SqlGroupExpr> PartitionBy { get; init; } = [];
}

/// <summary>Whether the <paramref name="Place"/> of a row, from one, is among the first <paramref name="Count"/> (094).</summary>
internal sealed record WithinFirstExpr(SqlExpr Place, SqlLimit Count) : SqlExpr;
