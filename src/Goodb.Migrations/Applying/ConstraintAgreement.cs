using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares primary keys, unique constraints, checks, and foreign keys declared by the applied migrations against
/// what a database catalog holds.
/// </summary>
internal static class ConstraintAgreement
{
    public static ConstraintCatalogReview Compare(
        IReadOnlyList<InspectedTable> inspected,
        IConstraintDialect dialect
    )
    {
        var missing = new List<string>();
        var constraintWarnings = new List<string>();
        var fkMismatched = new List<string>();
        var fkWarnings = new List<string>();

        foreach (var (table, actual) in inspected)
        {
            var tableLabel = dialect.FormatTable(table.Table);

            CompareConstraints(table, tableLabel, actual, dialect, missing, constraintWarnings);

            if (table.ForeignKeys.Count == 0)
            {
                continue;
            }

            var fkFindings = ForeignKeyAgreement.Compare(
                table,
                tableLabel,
                actual.ForeignKeys,
                dialect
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

    public static string NotValidMessage(
        string tableLabel,
        string subject,
        string validateRemedy
    ) => $"{tableLabel} {subject} is NOT VALID: existing rows were never checked. {validateRemedy}";

    private static void CompareConstraints(
        PhysicalTable table,
        string tableLabel,
        FoundTableConstraints actual,
        IConstraintDialect dialect,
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
        IConstraintDialect dialect,
        List<string> missing,
        List<string> warnings
    )
    {
        if (
            actual.PrimaryKey is { } found
            && ColumnsInOrderMatch(constraint.Columns, found.Columns, dialect)
        )
        {
            if (found.IsDeferrable)
            {
                missing.Add(
                    DeferrableMessage(
                        tableLabel,
                        "primary key",
                        constraint,
                        dialect.FormatConstraintRemedy(table.Table, constraint, found.Name)
                    )
                );

                return;
            }

            if (
                !found.IsValid
                && found.Name is { } name
                && dialect.FormatValidateRemedy(table.Table, name) is { } validate
            )
            {
                warnings.Add(NotValidMessage(tableLabel, $"primary key \"{name}\"", validate));
            }

            return;
        }

        var cols = QuotedNames(constraint.Columns);

        missing.Add(
            $"{tableLabel} has no primary key over {cols} (declared as \"{constraint.Name}\"). "
                + dialect.FormatConstraintRemedy(table.Table, constraint, actual.PrimaryKey?.Name)
        );
    }

    private static void CompareUnique(
        PhysicalTable table,
        string tableLabel,
        ConstraintDef constraint,
        FoundTableConstraints actual,
        IConstraintDialect dialect,
        List<string> missing,
        List<string> warnings
    )
    {
        var candidates = actual
            .Uniques.Where(x => ColumnsInOrderMatch(constraint.Columns, x.Columns, dialect))
            .ToList();

        var expectedName = dialect.NormalizeName(constraint.Name);

        // The one that is as declared, where the table has more than one over these columns. If none is, the one of the
        // declared name: the statement that makes it again needs that name.
        var matched = candidates
            .OrderBy(x => x.IsDeferrable)
            .ThenByDescending(x => x.IsValid)
            .ThenByDescending(x =>
                x.Name is { } name && dialect.NameComparer.Equals(name, expectedName)
            )
            .FirstOrDefault();

        if (matched is { IsDeferrable: true })
        {
            missing.Add(
                DeferrableMessage(
                    tableLabel,
                    "unique constraint",
                    constraint,
                    dialect.FormatUniqueRemedy(table, constraint, matched.Name, actual)
                )
            );

            return;
        }

        if (matched is not null)
        {
            if (
                !matched.IsValid
                && matched.Name is { } name
                && dialect.FormatValidateRemedy(table.Table, name) is { } validate
            )
            {
                warnings.Add(
                    NotValidMessage(tableLabel, $"unique constraint \"{name}\"", validate)
                );
            }

            return;
        }

        var sameName = actual
            .Uniques.FirstOrDefault(x =>
                x.Name is { } name && dialect.NameComparer.Equals(name, expectedName)
            )
            ?.Name;

        var cols = QuotedNames(constraint.Columns);

        missing.Add(
            $"{tableLabel} has no unique constraint over {cols} (declared as \"{constraint.Name}\"). "
                + dialect.FormatUniqueRemedy(table, constraint, sameName, actual)
        );
    }

    // No declaration says that a key is deferrable, and 'on conflict' does not take such a one.
    private static string DeferrableMessage(
        string tableLabel,
        string subject,
        ConstraintDef constraint,
        string remedy
    ) =>
        $"{tableLabel} does not have the {subject} \"{constraint.Name}\" over {QuotedNames(constraint.Columns)} "
        + "as the migrations have it: it is deferrable, and the declared one is not. "
        + remedy;

    private static void CompareCheck(
        PhysicalTable table,
        string tableLabel,
        ConstraintDef constraint,
        FoundTableConstraints actual,
        IConstraintDialect dialect,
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
            if (
                !matched.IsValid
                && dialect.FormatValidateRemedy(table.Table, matched.Name) is { } validate
            )
            {
                warnings.Add(NotValidMessage(tableLabel, $"check \"{matched.Name}\"", validate));
            }

            return;
        }

        missing.Add(MissingCheckMessage(table, tableLabel, constraint, actual, dialect));
    }

    private static string MissingCheckMessage(
        PhysicalTable table,
        string tableLabel,
        ConstraintDef constraint,
        FoundTableConstraints actual,
        IConstraintDialect dialect
    )
    {
        var absent = $"{tableLabel} has no check constraint named \"{constraint.Name}\"";
        var addRemedy = dialect.FormatConstraintRemedy(table.Table, constraint);
        var candidates = UndeclaredChecksOver(constraint.Columns, table, actual, dialect);

        var renameRemedies = candidates
            .Select(x => dialect.FormatRenameRemedy(table.Table, x, constraint.Name))
            .OfType<string>()
            .ToList();

        if (renameRemedies.Count == 0)
        {
            return $"{absent} (it may exist under another name; pin an existing check with "
                + $"'name: \"<existing>\"' in the schema). {addRemedy}";
        }

        // The applied migrations hold the check of a scalar as one of each member, so nothing here says which it is.
        return $"{absent}. The database has {QuotedNames(candidates)} over {QuotedNames(constraint.Columns)}, "
            + "which no declaration names. Goodb does not compare the conditions, so compare them. "
            + $"Where one says the same, rename it, which reads no row. {string.Join(" or ", renameRemedies)} "
            + "A check that the schema declares on the member, and not on a scalar, can take the name of the "
            + $"database with 'name:' instead. Where none says the same, add the check. {addRemedy}";
    }

    private static List<string> UndeclaredChecksOver(
        IReadOnlyList<string> columns,
        PhysicalTable table,
        FoundTableConstraints actual,
        IConstraintDialect dialect
    )
    {
        // A rule of the entity does not say its columns.
        if (columns.Count == 0)
        {
            return [];
        }

        var declared = dialect
            .ExpectedConstraints(table)
            .Select(x => dialect.NormalizeName(x.Name))
            .ToHashSet(dialect.NameComparer);

        var expected = columns.Select(dialect.NormalizeName).ToHashSet(dialect.NameComparer);

        return
        [
            .. actual
                .Checks.Where(x => !declared.Contains(x.Name) && expected.SetEquals(x.Columns))
                .Select(x => x.Name),
        ];
    }

    private static bool ColumnsInOrderMatch(
        IReadOnlyList<string> expected,
        IReadOnlyList<string> actual,
        IConstraintDialect dialect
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

    private static string QuotedNames(IEnumerable<string> names) =>
        string.Join(", ", names.Select(x => $"\"{x}\""));
}
