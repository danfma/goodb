using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Dialect-specific naming, filtering, and remediation formatting for comparing table constraints and foreign keys.
/// </summary>
internal interface IConstraintDialect
{
    IEqualityComparer<string> NameComparer { get; }

    string NormalizeName(string name);

    string FormatTable(TableRef table);

    TableRef NormalizeExpectedTarget(TableRef target);

    IReadOnlyList<ConstraintDef> ExpectedConstraints(PhysicalTable table);

    string FormatConstraintRemedy(
        TableRef table,
        ConstraintDef constraint,
        string? existingConstraintName = null
    );

    string FormatForeignKeyRemedy(
        TableRef table,
        ForeignKeyDef definition,
        FoundForeignKey? existing
    );

    string? FormatValidateRemedy(TableRef table, string constraintName);

    /// <summary>What gives a constraint another name, or null where the database renames none.</summary>
    string? FormatRenameRemedy(TableRef table, string from, string to);
}
