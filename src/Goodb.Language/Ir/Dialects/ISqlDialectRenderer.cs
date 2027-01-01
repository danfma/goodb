using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// A build-time renderer that turns the provider-neutral <see cref="SqlStatement"/> IR into one SQL
/// dialect's text (spec 005 FR-003/FR-004, research D1). The generator owns one renderer per target SQL
/// dialect and renders a variant per registered renderer at build time; generated code then selects the
/// variant by the session's <c>DialectId</c> at runtime (no runtime SQL compilation). Lexical concerns
/// (identifier quoting, placeholders, casts, type names, native functions, schema/table qualification)
/// live here, NOT in the IR — keeping the IR neutral so a future non-SQL strategy can consume it (SC-004).
/// </summary>
internal interface ISqlDialectRenderer
{
    /// <summary>
    /// The <c>DialectId</c> enum member name this renderer targets (e.g. <c>PostgreSql</c>); emitted as
    /// <c>global::Goodb.Abstractions.Providers.DialectId.{EnumMember}</c> in the generated variant switch.
    /// </summary>
    string EnumMember { get; }

    /// <summary>The database of the dialect, which a function may have a name of its own in.</summary>
    DatabaseName Database { get; }

    /// <summary>Whether this dialect emits a real <c>CREATE SCHEMA</c> (false ⇒ schemas are folded away).</summary>
    bool RendersCreateSchema { get; }

    /// <summary>Whether a SELECT can lock the rows that it reads (059); a unit that does is refused where not.</summary>
    bool LocksRows { get; }

    /// <summary>Quotes a single identifier (table/column) for this dialect.</summary>
    string Quote(string identifier);

    /// <summary>Renders an (optionally schema-qualified) table reference for this dialect.</summary>
    string QualifyTable(TableRef table);

    /// <summary>Maps a GoodbQL value type to this dialect's SQL column type.</summary>
    string TypeName(string dslType);

    /// <summary>The type a column is created with.</summary>
    string ColumnTypeName(ColumnDef column);

    /// <summary>
    /// The cast a parameter needs to be stored in or compared with a column of type <paramref name="dslType"/>
    /// (e.g. <c>::jsonb</c>), or empty when its own type is enough.
    /// </summary>
    string ParameterCast(string dslType);

    /// <summary>
    /// The condition of a check or regular expression constraint, without its name; empty where the dialect does not
    /// enforce it.
    /// </summary>
    string CheckCondition(ConstraintDef constraint);

    /// <summary>
    /// What stands between the parentheses of <c>CREATE TABLE</c>: the columns, the constraints and, for a dialect that
    /// declares them there, the foreign keys.
    /// </summary>
    string TableElements(CreateTableStatement table);

    /// <summary>
    /// A column as <c>CREATE TABLE</c> and <c>ADD COLUMN</c> define it. <paramref name="tableKey"/> is the primary key
    /// that the table declares as a constraint, if it does.
    /// </summary>
    string ColumnDefinition(ColumnDef column, ConstraintDef? tableKey);

    /// <summary>
    /// A constraint of a table, with its name; empty where the dialect does not enforce it.
    /// </summary>
    string ConstraintDefinition(ConstraintDef constraint);

    /// <summary>A foreign key, with its name.</summary>
    string ForeignKeyDefinition(ForeignKeyDef foreignKey);

    /// <summary>What follows <c>DEFAULT</c> for a value that the schema fills in, given as PostgreSQL reads it.</summary>
    string DefaultExpression(string literal);

    /// <summary>Renders a statement node to this dialect's SQL text (the single string boundary).</summary>
    string Render(SqlStatement statement);

    /// <summary>
    /// Writes a statement with each constant in the place of its placeholder, for what binds nothing: a data statement of
    /// a migration (031) and the query of a view (099). It is otherwise the text that <see cref="Render"/> gives.
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="binds">Its constants, in the order of the parameter numbers.</param>
    string RenderWritten(SqlStatement statement, IReadOnlyList<SqlBind> binds);

    /// <summary>
    /// Whether the database keeps the rows of a <c>@materialized</c> view, and the indexes of its rules (099). Elsewhere
    /// it is a view as any other.
    /// </summary>
    bool KeepsRowsOfViews { get; }

    /// <summary>
    /// The statement that creates a view (099), whose <paramref name="columns"/> are those of the select list of
    /// <paramref name="query"/>, in its order.
    /// </summary>
    string CreateView(
        TableRef view,
        IReadOnlyList<string> columns,
        SqlStatement query,
        IReadOnlyList<SqlBind> binds,
        bool isMaterialized
    );

    /// <summary>The query that returns a row when the database has the view (099).</summary>
    string ViewExists(TableRef view, bool isMaterialized);

    /// <summary>
    /// The statement that fails, before a materialized view is made, where a table under what it reads has row level
    /// security (099, <c>ORM699</c>); empty for a database that has none.
    /// </summary>
    /// <param name="view">The view, which is not there.</param>
    string RefuseRowSecurityUnder(KeptRows view);

    /// <summary>
    /// The one statement that fails where a table under any of these materialized views, as they are in the database, has row
    /// level security (099, <c>ORM699</c>). One that is not there is passed over. Empty for a database that has none.
    /// </summary>
    /// <param name="views">The views, one at least.</param>
    /// <param name="asked">When it is asked, for the message to say what is left to do.</param>
    string RefuseRowSecurityUnderAny(IReadOnlyList<KeptRows> views, RowSecurityAsked asked);

    /// <summary>
    /// Renders a statement as fragments. With <paramref name="placeholders"/> false, a parameter is written as its
    /// bind number between markers, to be numbered at run time.
    /// </summary>
    System.Collections.Generic.IReadOnlyList<SqlFragment> Compose(
        SqlStatement statement,
        bool placeholders
    );
}
