using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>SQLite rules for comparing table constraints and formatting rebuild instructions.</summary>
internal sealed class SqliteConstraintDialect : IConstraintDialect
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private SqliteConstraintDialect() { }

    public static SqliteConstraintDialect Instance { get; } = new();

    public IEqualityComparer<string> NameComparer => SqliteNameComparer.Instance;

    public bool SetsSomeColumnsToNull => false;

    public string NormalizeName(string name) => name;

    public string FormatTable(TableRef table) => Renderer.QualifyTable(table);

    public TableRef NormalizeExpectedTarget(TableRef target) =>
        new(null, SqliteRenderer.TableName(target));

    public IReadOnlyList<ConstraintDef> ExpectedConstraints(PhysicalTable table) =>
        ExpectedOf(table);

    public string FormatConstraintRemedy(
        TableRef table,
        ConstraintDef constraint,
        string? existingConstraintName = null
    ) => RebuildRemedy(Renderer.QualifyTable(table), Renderer.ConstraintDefinition(constraint));

    public string FormatUniqueRemedy(
        PhysicalTable table,
        ConstraintDef constraint,
        string? existingConstraintName,
        FoundTableConstraints actual
    ) => FormatConstraintRemedy(table.Table, constraint, existingConstraintName);

    public string FormatForeignKeyRemedy(
        TableRef table,
        ForeignKeyDef definition,
        FoundForeignKey? existing
    ) =>
        definition.SetNullColumns.Count > 0
            ? $"SQLite does not support column-scoped ON DELETE SET NULL ({string.Join(", ", definition.SetNullColumns.Select(Renderer.Quote))})."
            : RebuildRemedy(
                Renderer.QualifyTable(table),
                Renderer.ForeignKeyDefinition(definition)
            );

    // Whatever else the clause says, as an ON UPDATE, is not of the schema and stays.
    public string FormatCheckAtCommitRemedy(TableRef table, FoundForeignKey existing)
    {
        var columns = string.Join(", ", existing.Columns.Select(x => Renderer.Quote(x.Column)));
        var time = SqlDialectRendererBase.CheckTimeClause(ForeignKeyCheckTime.Commit).Trim();

        return RebuildRemedy(
            Renderer.QualifyTable(table),
            $"the clause of its foreign key over {columns} kept as it is written there and only {time} added "
                + "(in place of its [NOT] DEFERRABLE [INITIALLY …], if it has one)"
        );
    }

    public string? FormatValidateRemedy(TableRef table, string constraintName) => null;

    public string? FormatRenameRemedy(TableRef table, string from, string to) => null;

    public static IReadOnlyList<ConstraintDef> ExpectedOf(PhysicalTable table) =>
        [
            .. SqliteTranslation
                .Instance.ConstraintsKept(table)
                .Where(x => Renderer.ConstraintDefinition(x).Length > 0),
        ];

    /// <summary>What has a table made again, as SQLite changes none of its clauses in place.</summary>
    public static string RebuildRemedy(string tableLabel, string clause) =>
        $"Run PRAGMA foreign_keys = OFF before BEGIN, then inside the transaction rebuild {tableLabel} "
        + $"with {clause}, run PRAGMA foreign_key_check, COMMIT, "
        + "and run PRAGMA foreign_keys = ON after COMMIT.";
}
