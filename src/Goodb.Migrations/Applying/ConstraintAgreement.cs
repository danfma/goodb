using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>Dialect-specific rules for comparing table constraints and formatting remediation instructions.</summary>
internal sealed record ConstraintDialect(
    IEqualityComparer<string> NameComparer,
    Func<string, string> NormalizeName,
    Func<TableRef, string> FormatTable,
    Func<TableRef, TableRef> NormalizeExpectedTarget,
    Func<PhysicalTable, IReadOnlyList<ConstraintDef>> ExpectedConstraints,
    Func<TableRef, ConstraintDef, string> FormatConstraintRemedy,
    Func<TableRef, ForeignKeyDef, FoundForeignKey?, string> FormatForeignKeyRemedy,
    Func<TableRef, string, string>? FormatValidateRemedy = null
);

/// <summary>
/// Compares primary keys, unique constraints, checks, and foreign keys declared by the applied migrations against
/// what a database catalog holds.
/// </summary>
internal static class ConstraintAgreement
{
    public static ConstraintCatalogReview Compare(
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlyList<FoundTableConstraints> actualByTable,
        ConstraintDialect dialect
    )
    {
        var missing = new List<string>();
        var constraintWarnings = new List<string>();
        var fkMismatched = new List<string>();
        var fkWarnings = new List<string>();

        for (var i = 0; i < tables.Count; i++)
        {
            var table = tables[i];
            var actual = actualByTable[i];
            var tableLabel = dialect.FormatTable(table.Table);

            CompareConstraints(table, tableLabel, actual, dialect, missing, constraintWarnings);

            if (table.ForeignKeys.Count == 0)
            {
                continue;
            }

            var fkDialect = new ForeignKeyDialect(
                dialect.NameComparer,
                dialect.NormalizeName,
                dialect.FormatTable,
                dialect.NormalizeExpectedTarget,
                (definition, existing) =>
                    dialect.FormatForeignKeyRemedy(table.Table, definition, existing),
                dialect.FormatValidateRemedy is { } validate
                    ? name => validate(table.Table, name)
                    : null
            );

            var fkFindings = ForeignKeyAgreement.Compare(
                table,
                tableLabel,
                actual.ForeignKeys,
                fkDialect
            );

            missing.AddRange(fkFindings.Missing);
            constraintWarnings.AddRange(fkFindings.ValidationWarnings);
            fkMismatched.AddRange(fkFindings.Mismatched);
            fkWarnings.AddRange(fkFindings.Warnings);
        }

        return new ConstraintCatalogReview(
            new ConstraintReview(missing, constraintWarnings),
            new ForeignKeyReview(fkMismatched, fkWarnings)
        );
    }

    private static void CompareConstraints(
        PhysicalTable table,
        string tableLabel,
        FoundTableConstraints actual,
        ConstraintDialect dialect,
        List<string> missing,
        List<string> warnings
    )
    {
        foreach (var constraint in dialect.ExpectedConstraints(table))
        {
            switch (constraint.Kind)
            {
                case ConstraintIrKind.PrimaryKey:
                    ComparePrimaryKey(
                        table,
                        tableLabel,
                        constraint,
                        actual,
                        dialect,
                        missing,
                        warnings
                    );
                    break;
                case ConstraintIrKind.Unique:
                    CompareUnique(
                        table,
                        tableLabel,
                        constraint,
                        actual,
                        dialect,
                        missing,
                        warnings
                    );
                    break;
                case ConstraintIrKind.Check:
                case ConstraintIrKind.Regex:
                    CompareCheck(table, tableLabel, constraint, actual, dialect, missing, warnings);
                    break;
            }
        }
    }

    private static void ComparePrimaryKey(
        PhysicalTable table,
        string tableLabel,
        ConstraintDef constraint,
        FoundTableConstraints actual,
        ConstraintDialect dialect,
        List<string> missing,
        List<string> warnings
    )
    {
        if (
            actual.PrimaryKey is { } found
            && ColumnsInOrderMatch(constraint.Columns, found.Columns, dialect)
        )
        {
            if (
                !found.IsValid
                && found.Name is { } name
                && dialect.FormatValidateRemedy is { } validate
            )
            {
                warnings.Add(
                    NotValidMessage(tableLabel, "primary key", name, validate(table.Table, name))
                );
            }

            return;
        }

        var cols = FormatColumns(constraint.Columns);

        missing.Add(
            $"{tableLabel} has no primary key over {cols} (declared as \"{constraint.Name}\"). "
                + dialect.FormatConstraintRemedy(table.Table, constraint)
        );
    }

    private static void CompareUnique(
        PhysicalTable table,
        string tableLabel,
        ConstraintDef constraint,
        FoundTableConstraints actual,
        ConstraintDialect dialect,
        List<string> missing,
        List<string> warnings
    )
    {
        var candidates = actual
            .Uniques.Where(x => ColumnsInOrderMatch(constraint.Columns, x.Columns, dialect))
            .ToList();

        var matched = candidates.FirstOrDefault(x => x.IsValid) ?? candidates.FirstOrDefault();

        if (matched is not null)
        {
            if (
                !matched.IsValid
                && matched.Name is { } name
                && dialect.FormatValidateRemedy is { } validate
            )
            {
                warnings.Add(
                    NotValidMessage(
                        tableLabel,
                        "unique constraint",
                        name,
                        validate(table.Table, name)
                    )
                );
            }

            return;
        }

        var cols = FormatColumns(constraint.Columns);

        missing.Add(
            $"{tableLabel} has no unique constraint over {cols} (declared as \"{constraint.Name}\"). "
                + dialect.FormatConstraintRemedy(table.Table, constraint)
        );
    }

    private static void CompareCheck(
        PhysicalTable table,
        string tableLabel,
        ConstraintDef constraint,
        FoundTableConstraints actual,
        ConstraintDialect dialect,
        List<string> missing,
        List<string> warnings
    )
    {
        var expectedName = dialect.NormalizeName(constraint.Name);

        var candidates = actual
            .Checks.Where(x => dialect.NameComparer.Equals(x.Name, expectedName))
            .ToList();

        var matched = candidates.FirstOrDefault(x => x.IsValid) ?? candidates.FirstOrDefault();

        if (matched is not null)
        {
            if (!matched.IsValid && dialect.FormatValidateRemedy is { } validate)
            {
                warnings.Add(
                    NotValidMessage(
                        tableLabel,
                        "check",
                        matched.Name,
                        validate(table.Table, matched.Name)
                    )
                );
            }

            return;
        }

        missing.Add(
            $"{tableLabel} has no check constraint named \"{constraint.Name}\" "
                + "(it may exist under another name; pin an existing check with 'name: \"<existing>\"' in the schema). "
                + dialect.FormatConstraintRemedy(table.Table, constraint)
        );
    }

    private static bool ColumnsInOrderMatch(
        IReadOnlyList<string> expected,
        IReadOnlyList<string> actual,
        ConstraintDialect dialect
    )
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }

        for (var i = 0; i < expected.Count; i++)
        {
            if (!dialect.NameComparer.Equals(actual[i], dialect.NormalizeName(expected[i])))
            {
                return false;
            }
        }

        return true;
    }

    private static string NotValidMessage(
        string tableLabel,
        string kind,
        string name,
        string validateRemedy
    ) =>
        $"{tableLabel} {kind} \"{name}\" is NOT VALID: existing rows were never checked. {validateRemedy}";

    private static string FormatColumns(IEnumerable<string> columns) =>
        string.Join(", ", columns.Select(x => $"\"{x}\""));
}
