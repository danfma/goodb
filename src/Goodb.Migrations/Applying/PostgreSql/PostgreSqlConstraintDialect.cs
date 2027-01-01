using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>PostgreSQL rules for comparing table constraints and formatting remediation statements.</summary>
internal sealed class PostgreSqlConstraintDialect(string currentSchema) : IConstraintDialect
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public IEqualityComparer<string> NameComparer => StringComparer.Ordinal;

    public bool SetsSomeColumnsToNull => true;

    public string NormalizeName(string name) => ConstraintNames.AsStored(name);

    public string FormatTable(TableRef table) => Renderer.QualifyTable(table);

    public TableRef NormalizeExpectedTarget(TableRef target)
    {
        var schema = string.IsNullOrEmpty(target.Schema) ? currentSchema : target.Schema;

        return new TableRef(
            ConstraintNames.AsStored(schema),
            ConstraintNames.AsStored(target.Name)
        );
    }

    public IReadOnlyList<ConstraintDef> ExpectedConstraints(PhysicalTable table) =>
        ExpectedOf(table);

    public string FormatConstraintRemedy(
        TableRef table,
        ConstraintDef constraint,
        string? existingConstraintName = null
    ) => AddRemedy(table, Renderer.ConstraintDefinition(constraint), existingConstraintName);

    public string FormatUniqueRemedy(
        PhysicalTable table,
        ConstraintDef constraint,
        string? existingConstraintName,
        FoundTableConstraints actual
    )
    {
        var overIndex = new UniqueOverIndex(table, constraint, existingConstraintName, actual);

        var added = overIndex.Serving is { } index
            ? $"CONSTRAINT {Renderer.Quote(constraint.Name)} UNIQUE USING INDEX {Renderer.Quote(index.Name)}"
            : Renderer.ConstraintDefinition(constraint);

        return overIndex.Explanation + AddRemedy(table.Table, added, existingConstraintName);
    }

    public string FormatForeignKeyRemedy(
        TableRef table,
        ForeignKeyDef definition,
        FoundForeignKey? existing
    ) => AddRemedy(table, Renderer.ForeignKeyDefinition(definition), existing?.Name);

    // Every constraint of PostgreSQL has a name.
    public string FormatCheckAtCommitRemedy(TableRef table, FoundForeignKey existing) =>
        $"Run: ALTER TABLE {Renderer.QualifyTable(table)} ALTER CONSTRAINT {Renderer.Quote(existing.Name!)}"
        + $"{SqlDialectRendererBase.CheckTimeClause(ForeignKeyCheckTime.Commit)};";

    public string FormatValidateRemedy(TableRef table, string constraintName) =>
        $"Run: ALTER TABLE {Renderer.QualifyTable(table)} VALIDATE CONSTRAINT {Renderer.Quote(constraintName)};";

    public string FormatRenameRemedy(TableRef table, string from, string to) =>
        $"Run: ALTER TABLE {Renderer.QualifyTable(table)} RENAME CONSTRAINT {Renderer.Quote(from)} TO {Renderer.Quote(to)};";

    public static IReadOnlyList<ConstraintDef> ExpectedOf(PhysicalTable table) =>
        [
            .. PostgreSqlTranslation
                .Instance.ConstraintsKept(table)
                .Where(x => Renderer.ConstraintDefinition(x).Length > 0),
        ];

    private static string AddRemedy(TableRef table, string added, string? dropped)
    {
        var qualified = Renderer.QualifyTable(table);

        return dropped is null
            ? $"Run: ALTER TABLE {qualified} ADD {added};"
            : $"Run: ALTER TABLE {qualified} DROP CONSTRAINT {Renderer.Quote(dropped)}, ADD {added};";
    }
}
