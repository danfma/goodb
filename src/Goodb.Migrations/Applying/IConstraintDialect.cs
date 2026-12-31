using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Dialect-specific naming, filtering, and remediation formatting for comparing table constraints and foreign keys.
/// </summary>
internal interface IConstraintDialect
{
    IEqualityComparer<string> NameComparer { get; }

    /// <summary>Whether <c>ON DELETE SET NULL</c> may name some of the columns of the key.</summary>
    bool SetsSomeColumnsToNull { get; }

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

    /// <summary>What has a key of the database checked at the commit, and changes nothing else of it (097).</summary>
    string FormatCheckAtCommitRemedy(TableRef table, FoundForeignKey existing);

    string? FormatValidateRemedy(TableRef table, string constraintName);

    /// <summary>What gives a constraint another name, or null where the database renames none.</summary>
    string? FormatRenameRemedy(TableRef table, string from, string to);
}
