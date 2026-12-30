using Goodb.Migrations.Translation;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the foreign keys declared for a table with the ones read from a database catalog (084).
/// </summary>
internal static class ForeignKeyAgreement
{
    public static ForeignKeyFindings Compare(
        PhysicalTable table,
        string tableLabel,
        IReadOnlyList<FoundForeignKey> actual,
        IConstraintDialect dialect
    )
    {
        var mismatched = new List<string>();
        var missing = new List<string>();
        var warnings = new List<string>();
        var validationWarnings = new List<string>();

        foreach (var expected in table.ForeignKeys)
        {
            var definition = expected.Definition;
            var expectedTarget = dialect.NormalizeExpectedTarget(definition.References);
            var matched = Match(definition, expectedTarget, actual, dialect);
            var cols = FormatColumns(definition);
            var target = dialect.FormatTable(definition.References);

            if (matched is null)
            {
                if (
                    MatchDifferentKey(table, definition, expectedTarget, actual, dialect) is
                    { } wrongKey
                )
                {
                    CompareReferencedKey(
                        table.Table,
                        tableLabel,
                        definition,
                        wrongKey,
                        dialect,
                        mismatched
                    );
                }
                else
                {
                    missing.Add(
                        MissingMessage(table.Table, tableLabel, definition, cols, target, dialect)
                    );
                }

                continue;
            }

            if (definition.DeleteRule != ForeignKeyDeleteRule.None)
            {
                if (!RuleMatches(definition, matched, dialect))
                {
                    AddDeleteRuleMismatch(
                        table.Table,
                        tableLabel,
                        definition,
                        matched,
                        cols,
                        target,
                        dialect,
                        mismatched
                    );

                    continue;
                }
            }
            else if (matched.Action != DatabaseDeleteAction.NoAction)
            {
                var actualClause = FormatAction(matched.Action, matched.SetNullColumns);

                warnings.Add(
                    $"{tableLabel} {KeyLabel(matched, cols, target)} has {actualClause}, "
                        + "which the schema does not declare."
                );
            }

            if (NameRemark(table.Table, definition, matched, actual, dialect) is { } remark)
            {
                warnings.Add($"{tableLabel} {KeyLabel(matched, cols, target)} {remark}");
            }

            if (
                !matched.IsValid
                && matched.Name is { } fkName
                && dialect.FormatValidateRemedy(table.Table, fkName) is { } validate
            )
            {
                validationWarnings.Add(
                    ConstraintAgreement.NotValidMessage(
                        tableLabel,
                        KeyLabel(matched, cols, target),
                        validate
                    )
                );
            }
        }

        return new ForeignKeyFindings(tableLabel, mismatched, warnings)
        {
            Missing = missing,
            ValidationWarnings = validationWarnings,
        };
    }

    // Of a name that the schema writes: a derived one is that of no database that was taken over.
    private static string? NameRemark(
        TableRef table,
        ForeignKeyDef definition,
        FoundForeignKey matched,
        IReadOnlyList<FoundForeignKey> actual,
        IConstraintDialect dialect
    )
    {
        if (
            !definition.IsNameWritten
            || matched.Name is not { } found
            || dialect.FormatRenameRemedy(table, found, definition.Name) is not { } rename
        )
        {
            return null;
        }

        var written = dialect.NormalizeName(definition.Name);

        var holder = actual.FirstOrDefault(x =>
            x.Name is { } name && dialect.NameComparer.Equals(name, written)
        );

        if (holder is null)
        {
            return $"is named \"{definition.Name}\" in the schema. {rename}";
        }

        // The one of that name, or another one over the same columns to the same target.
        return
            ColumnsMatch(definition.Columns, holder.Columns, dialect)
            && TargetsMatch(holder.Target, matched.Target, dialect)
            ? null
            : $"is named \"{definition.Name}\" in the schema, which is the name of another foreign key of the table: "
                + "correct '@foreign_key(name: …)'.";
    }

    private static string MissingMessage(
        TableRef table,
        string tableLabel,
        ForeignKeyDef definition,
        string cols,
        string target,
        IConstraintDialect dialect
    )
    {
        var referenced = FormatColumns(definition.Columns.Select(x => x.Referenced));

        var ruleClause =
            definition.DeleteRule != ForeignKeyDeleteRule.None
                ? $" with {FormatAction(ActionOf(definition.DeleteRule), definition.SetNullColumns)}"
                : string.Empty;

        return $"{tableLabel} has no foreign key over {cols} to {target} ({referenced})"
            + $"{ruleClause} (declared as \"{definition.Name}\"). "
            + dialect.FormatForeignKeyRemedy(table, definition, null);
    }

    private static void AddDeleteRuleMismatch(
        TableRef table,
        string tableLabel,
        ForeignKeyDef definition,
        FoundForeignKey matched,
        string cols,
        string target,
        IConstraintDialect dialect,
        List<string> mismatched
    )
    {
        var expectedClause = FormatAction(
            ActionOf(definition.DeleteRule),
            definition.SetNullColumns
        );

        var actualClause = FormatAction(matched.Action, matched.SetNullColumns);

        mismatched.Add(
            $"{tableLabel} {KeyLabel(matched, cols, target)} has {actualClause}, "
                + $"and the schema declares {expectedClause}. "
                + dialect.FormatForeignKeyRemedy(table, definition, matched)
        );
    }

    private static void CompareReferencedKey(
        TableRef table,
        string tableLabel,
        ForeignKeyDef definition,
        FoundForeignKey wrongKey,
        IConstraintDialect dialect,
        List<string> mismatched
    )
    {
        var actualCols = FormatColumns(wrongKey.Columns.Select(x => x.Column));
        var actualTarget = dialect.FormatTable(wrongKey.Target);
        var actualReferenced = FormatColumns(wrongKey.Columns.Select(x => x.Referenced));
        var expectedCols = FormatColumns(definition);
        var expectedTarget = dialect.FormatTable(definition.References);
        var expectedReferenced = FormatColumns(definition.Columns.Select(x => x.Referenced));

        mismatched.Add(
            $"{tableLabel} {KeyLabel(wrongKey, actualCols, actualTarget)} references ({actualReferenced}), "
                + $"and the schema declares over {expectedCols} to {expectedTarget} ({expectedReferenced}). "
                + dialect.FormatForeignKeyRemedy(table, definition, wrongKey)
        );
    }

    private static string FormatColumns(ForeignKeyDef definition) =>
        FormatColumns(definition.Columns.Select(x => x.Column));

    private static string FormatColumns(IEnumerable<string> columns) =>
        string.Join(", ", columns.Select(x => $"\"{x}\""));

    private static FoundForeignKey? MatchDifferentKey(
        PhysicalTable table,
        ForeignKeyDef definition,
        TableRef expectedTarget,
        IReadOnlyList<FoundForeignKey> actual,
        IConstraintDialect dialect
    )
    {
        var unmatched = actual
            .Where(candidate => !MatchedByAnyExpected(table, candidate, dialect))
            .ToList();

        if (
            unmatched.FirstOrDefault(x =>
                LocalColumnsMatch(definition.Columns, x.Columns, dialect)
            ) is
            { } sameLocal
        )
        {
            return sameLocal;
        }

        return unmatched.FirstOrDefault(x =>
            TargetsMatch(x.Target, expectedTarget, dialect)
            && (
                (
                    definition.Columns.Count > 1
                    && x.Columns.Count > 0
                    && IsLocalColumnSubset(x.Columns, definition.Columns, dialect)
                )
                || (
                    x.Columns.Count > 1
                    && definition.Columns.Count > 0
                    && IsLocalColumnSubset(definition.Columns, x.Columns, dialect)
                )
            )
        );
    }

    private static bool MatchedByAnyExpected(
        PhysicalTable table,
        FoundForeignKey candidate,
        IConstraintDialect dialect
    ) =>
        table.ForeignKeys.Any(x =>
            TargetsMatch(
                candidate.Target,
                dialect.NormalizeExpectedTarget(x.Definition.References),
                dialect
            ) && ColumnsMatch(x.Definition.Columns, candidate.Columns, dialect)
        );

    private static bool LocalColumnsMatch(
        EquatableArray<ForeignKeyColumn> expected,
        IReadOnlyList<ForeignKeyColumn> actual,
        IConstraintDialect dialect
    ) =>
        expected.Count == actual.Count
        && expected
            .Select(x => dialect.NormalizeName(x.Column))
            .ToHashSet(dialect.NameComparer)
            .SetEquals(actual.Select(x => dialect.NormalizeName(x.Column)));

    private static bool IsLocalColumnSubset(
        IEnumerable<ForeignKeyColumn> subset,
        IEnumerable<ForeignKeyColumn> superset,
        IConstraintDialect dialect
    )
    {
        var supersetColumns = superset
            .Select(x => dialect.NormalizeName(x.Column))
            .ToHashSet(dialect.NameComparer);

        return subset.All(x => supersetColumns.Contains(dialect.NormalizeName(x.Column)));
    }

    private static FoundForeignKey? Match(
        ForeignKeyDef definition,
        TableRef expectedTarget,
        IReadOnlyList<FoundForeignKey> actual,
        IConstraintDialect dialect
    )
    {
        var candidates = actual
            .Where(x =>
                TargetsMatch(x.Target, expectedTarget, dialect)
                && ColumnsMatch(definition.Columns, x.Columns, dialect)
            )
            .ToList();

        return candidates.FirstOrDefault(x => RuleMatches(definition, x, dialect) && x.IsValid)
            ?? candidates.FirstOrDefault(x => RuleMatches(definition, x, dialect))
            ?? candidates.FirstOrDefault(x => x.IsValid)
            ?? candidates.FirstOrDefault();
    }

    private static bool TargetsMatch(
        TableRef actual,
        TableRef expected,
        IConstraintDialect dialect
    ) =>
        dialect.NameComparer.Equals(actual.Schema ?? string.Empty, expected.Schema ?? string.Empty)
        && dialect.NameComparer.Equals(actual.Name, expected.Name);

    private static string KeyLabel(FoundForeignKey matched, string cols, string target) =>
        matched.Name is { } name
            ? $"foreign key \"{name}\" over {cols} to {target}"
            : $"foreign key over {cols} to {target}";

    private static DatabaseDeleteAction ActionOf(ForeignKeyDeleteRule rule) =>
        rule switch
        {
            ForeignKeyDeleteRule.Delete => DatabaseDeleteAction.Cascade,
            ForeignKeyDeleteRule.Null => DatabaseDeleteAction.SetNull,
            ForeignKeyDeleteRule.Restrict => DatabaseDeleteAction.Restrict,
            _ => DatabaseDeleteAction.NoAction,
        };

    private static string FormatAction(
        DatabaseDeleteAction action,
        IReadOnlyList<string> setNullColumns
    ) =>
        action switch
        {
            DatabaseDeleteAction.Cascade => "ON DELETE CASCADE",
            DatabaseDeleteAction.SetNull when setNullColumns.Count > 0 =>
                $"ON DELETE SET NULL ({string.Join(", ", setNullColumns)})",
            DatabaseDeleteAction.SetNull => "ON DELETE SET NULL",
            DatabaseDeleteAction.SetDefault => "ON DELETE SET DEFAULT",
            DatabaseDeleteAction.Restrict => "ON DELETE RESTRICT",
            _ => "ON DELETE NO ACTION",
        };

    private static bool RuleMatches(
        ForeignKeyDef expected,
        FoundForeignKey actual,
        IConstraintDialect dialect
    )
    {
        if (actual.Action != ActionOf(expected.DeleteRule))
        {
            return false;
        }

        if (expected.DeleteRule != ForeignKeyDeleteRule.Null)
        {
            return true;
        }

        return expected.SetNullColumns.Count == actual.SetNullColumns.Count
            && expected
                .SetNullColumns.Select(dialect.NormalizeName)
                .ToHashSet(dialect.NameComparer)
                .SetEquals(actual.SetNullColumns);
    }

    private static bool ColumnsMatch(
        EquatableArray<ForeignKeyColumn> expected,
        IReadOnlyList<ForeignKeyColumn> actual,
        IConstraintDialect dialect
    )
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }

        var remaining = actual.ToList();

        foreach (var pair in expected)
        {
            var expectedColumn = dialect.NormalizeName(pair.Column);
            var expectedReferenced = dialect.NormalizeName(pair.Referenced);

            var index = remaining.FindIndex(x =>
                dialect.NameComparer.Equals(x.Column, expectedColumn)
                && dialect.NameComparer.Equals(x.Referenced, expectedReferenced)
            );

            if (index < 0)
            {
                return false;
            }

            remaining.RemoveAt(index);
        }

        return true;
    }
}
