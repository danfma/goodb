using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>
/// SQLite renderer for **dry-run preview** (prototype: apply is PostgreSQL-only). SQLite's
/// <c>ALTER TABLE</c> is limited — it cannot drop a constraint and (historically) drop-column support is
/// constrained — so those operations render as <see langword="null"/> (reported as unsupported-for-provider
/// rather than emitting invalid SQL). Schema is folded into the table name (no CREATE SCHEMA).
/// </summary>
internal sealed class SqliteMigrationDdl : MigrationDdlRendererBase
{
    private const string Now = ColumnDefaults.Now;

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

    // As the generator's SqliteRenderer: a whole number compared as a Decimal or a Float, and string literals left alone.
    private const string ComparedWholePattern =
        @"('(?:[^']|'')*')|CAST\((""[^""]*""|'(?:[^']|'')*'|(?:- )?\d+(?:\.\d+)?) AS (numeric|real)\)";

    public override DialectId Dialect => DialectId.Sqlite;

    private protected override ISqlDialectRenderer SchemaRenderer => SqliteRenderer.Instance;

    protected override bool RendersCreateSchema => false;

    protected override bool DeclaresForeignKeysInTable => true;

    // As the generator's SqliteRenderer.
    protected override string RenderGenerated(ColumnSnapshot column, ConstraintSnapshot? key) =>
        (key is null ? string.Empty : " CONSTRAINT " + Quote(key.Name))
        + " PRIMARY KEY AUTOINCREMENT";

    protected override bool IsDeclaredByColumn(
        ConstraintSnapshot constraint,
        TableSnapshot table
    ) =>
        constraint.Kind == ConstraintSnapshotKind.PrimaryKey
        && table.Columns.Any(x => x.IsGenerated);

    // As the generator's SqliteRenderer.TableName.
    private protected override string QualifyTable(QualifiedTableName table) =>
        table.Schema is null || table.IsExplicit
            ? Quote(table.Name)
            : Quote(table.Schema + "." + table.Name);

    protected override string? AddIfAbsent(string table, string constraint, string addition) =>
        null;

    protected override string LiteralFor(string literal, string dslType) =>
        ColumnDefaults.IsEmptyArray(literal, dslType) ? "'[]'" : literal;

    // As the generator's SqliteRenderer.
    protected override string RenderColumnDefault(string literal) =>
        literal == Now ? "(strftime('%Y-%m-%d %H:%M:%f000', 'now'))"
        : literal.StartsWith('\'') ? literal
        : BareLiterals(literal);

    // As the generator's SqliteRenderer: a date and time is stored without its type or offset.
    protected override string RenderConstraint(ConstraintSnapshot constraint) =>
        constraint.Kind == ConstraintSnapshotKind.Check
            ? ForSqlite(
                base.RenderConstraint(
                    constraint with
                    {
                        CheckSql = constraint.SqliteCheckSql ?? constraint.CheckSql,
                    }
                )
            )
            : base.RenderConstraint(constraint);

    private static string ForSqlite(string check) =>
        Regex.Replace(
            BareLiterals(check),
            ComparedWholePattern,
            x =>
                x.Groups[1].Success ? x.Value
                : x.Groups[3].Value == "real" ? "goodb_single(" + x.Groups[2].Value + ")"
                : "CAST(" + x.Groups[2].Value + " AS TEXT) COLLATE goodb_decimal"
        );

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

    public override string? Render(MigrationOperation operation) =>
        operation switch
        {
            // SQLite ALTER TABLE cannot drop a table-level constraint, and adding one after creation is
            // unsupported — report rather than emit invalid SQL.
            AddConstraintOperation => null,
            DropConstraintOperation => null,
            DropColumnOperation => null,
            AddColumnOperation { Column.PrimaryKey: true } => null,
            // A generated column is the key, also when a constraint of the table is what says so.
            AddColumnOperation { Column.IsGenerated: true } => null,
            // SQLite adds a column only with a constant default.
            AddColumnOperation { Column.Default: Now } => null,
            _ => base.Render(operation),
        };
}
