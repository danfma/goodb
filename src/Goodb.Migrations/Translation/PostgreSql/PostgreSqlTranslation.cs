using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <inheritdoc cref="IDatabaseTranslation"/>
internal sealed class PostgreSqlTranslation : IDatabaseTranslation
{
    private PostgreSqlTranslation() { }

    public static PostgreSqlTranslation Instance { get; } = new();

    public DatabaseName Database => DatabaseName.PostgreSql;

    public SqlDialects Dialect => SqlDialects.PostgreSql;

    public string DialectName => "postgres";

    public string SkippedNote(string where) =>
        $"{where}: this 'sql' block is for SQLite alone: nothing of it runs on PostgreSQL.";

    public IReadOnlyList<ConstraintDef> ConstraintsKept(PhysicalTable table) =>
        FoldedConstraints.KeptByPostgreSql(table.Constraints);

    public string Written(TableRef table, ConstraintDef constraint) =>
        PostgreSqlRenderer.Instance.Render(new CreateTableStatement(table, [], [constraint]));

    public string? Written(TableRef table, IndexDef index) =>
        PostgreSqlRenderer.Instance.Render(
            new CreateIndexStatement(table, index, IfNotExists: false)
        );

    public IReadOnlyList<IndexDef> IndexesKept(PhysicalTable table) =>
        IndexComparison.IndexesOf(table);

    public bool ConditionReads(IndexDef index, string column) =>
        IndexConditions.Reads(index, column, PostgreSqlRenderer.Instance);

    public bool ConditionReads(ConstraintDef constraint, string column) =>
        IndexConditions.Reads(constraint, column, PostgreSqlRenderer.Instance);

    public string? Written(PolicyDef policy) => PostgreSqlRenderer.PolicyComment(policy);

    public string? SettingOf(string name) => name;

    // A table or an index of one schema, or a column or a constraint of one table.
    public bool NamesClash(IReadOnlyList<PhysicalTable> tables)
    {
        var kept = tables.Select(x => x with { Constraints = ConstraintsKept(x) }).ToList();

        var relations = kept.Select(x => (x.Table.Schema, x.Table.Name))
            .Concat(
                kept.SelectMany(x =>
                    IndexComparison.IndexNamesOf(x).Select(name => (x.Table.Schema, name))
                )
            )
            .ToList();

        return relations.Distinct().Count() != relations.Count
            || kept.Any(x =>
                HasTwoKeys(x)
                || x.Columns.Select(c => c.Definition.Name).Distinct().Count() != x.Columns.Count
                || x.Constraints.Select(c => c.Name).Distinct().Count() != x.Constraints.Count
            );
    }

    public IDatabaseEvolution Begin(NamingConvention convention) =>
        new PostgreSqlEvolution(convention);

    // As two members that are each written '@primary', which the replay sees at the end of the file alone.
    private static bool HasTwoKeys(PhysicalTable table)
    {
        var declared = (table.Declared.TableConstraints ?? [])
            .Where(x => x.Kind == ConstraintIrKind.PrimaryKey)
            .ToList();

        var onColumns = table.Declared.Columns.Count(x =>
            x.PrimaryKey && !declared.Any(key => key.Columns.Contains(x.Name))
        );

        return declared.Count + onColumns > 1;
    }
}
