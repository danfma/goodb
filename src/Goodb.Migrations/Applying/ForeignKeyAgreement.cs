using Goodb.Migrations.Translation;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>Dialect-specific rules for comparing foreign keys and formatting remediation instructions (084).</summary>
internal sealed record ForeignKeyDialect(
    IEqualityComparer<string> NameComparer,
    Func<TableRef, string> FormatTarget,
    Func<TableRef, TableRef> NormalizeExpectedTarget,
    Func<ForeignKeyDef, FoundForeignKey?, string> FormatRemedy
);

/// <summary>
/// Compares the foreign keys declared for a table with the ones read from a database catalog (084).
/// </summary>
internal static class ForeignKeyAgreement
{
    public static ForeignKeyFindings Compare(
        PhysicalTable table,
        string tableLabel,
        IReadOnlyList<FoundForeignKey> actual,
        ForeignKeyDialect dialect
    )
    {
        var mismatched = new List<string>();
        var warnings = new List<string>();

        foreach (var expected in table.ForeignKeys)
        {
            var definition = expected.Definition;
            var expectedTarget = dialect.NormalizeExpectedTarget(definition.References);
            var matched = Match(definition, expectedTarget, actual, dialect.NameComparer);
            var cols = FormatColumns(definition);
            var target = dialect.FormatTarget(definition.References);

            if (definition.DeleteRule != ForeignKeyDeleteRule.None)
            {
                CompareDeclared(tableLabel, definition, matched, dialect, mismatched);
            }
            else if (matched is { Action: not DatabaseDeleteAction.NoAction })
            {
                var actualClause = FormatAction(matched.Action, matched.SetNullColumns);

                warnings.Add(
                    $"{tableLabel} {KeyLabel(matched, cols, target)} has {actualClause}, "
                        + "which the schema does not declare."
                );
            }
        }

        return new ForeignKeyFindings(tableLabel, mismatched, warnings);
    }

    private static void CompareDeclared(
        string tableLabel,
        ForeignKeyDef definition,
        FoundForeignKey? matched,
        ForeignKeyDialect dialect,
        List<string> mismatched
    )
    {
        var cols = FormatColumns(definition);
        var target = dialect.FormatTarget(definition.References);

        var expectedClause = FormatAction(
            ActionOf(definition.DeleteRule),
            definition.SetNullColumns
        );

        if (matched is null)
        {
            mismatched.Add(
                $"{tableLabel} has no foreign key over {cols} to {target} with {expectedClause}. "
                    + dialect.FormatRemedy(definition, null)
            );

            return;
        }

        if (RuleMatches(definition, matched, dialect.NameComparer))
        {
            return;
        }

        var actualClause = FormatAction(matched.Action, matched.SetNullColumns);

        mismatched.Add(
            $"{tableLabel} {KeyLabel(matched, cols, target)} has {actualClause}, "
                + $"and the schema declares {expectedClause}. "
                + dialect.FormatRemedy(definition, matched)
        );
    }

    private static string FormatColumns(ForeignKeyDef definition) =>
        string.Join(", ", definition.Columns.Select(x => $"\"{x.Column}\""));

    private static FoundForeignKey? Match(
        ForeignKeyDef definition,
        TableRef expectedTarget,
        IReadOnlyList<FoundForeignKey> actual,
        IEqualityComparer<string> nameComparer
    )
    {
        var candidates = actual
            .Where(x =>
                TargetsMatch(x.Target, expectedTarget, nameComparer)
                && ColumnsMatch(definition.Columns, x.Columns, nameComparer)
            )
            .ToList();

        return candidates.FirstOrDefault(x => RuleMatches(definition, x, nameComparer))
            ?? candidates.FirstOrDefault();
    }

    private static bool TargetsMatch(
        TableRef actual,
        TableRef expected,
        IEqualityComparer<string> comparer
    ) =>
        comparer.Equals(actual.Schema ?? string.Empty, expected.Schema ?? string.Empty)
        && comparer.Equals(actual.Name, expected.Name);

    private static string KeyLabel(FoundForeignKey matched, string cols, string target) =>
        matched.Name is { } name
            ? $"foreign key \"{name}\" over {cols} to {target}"
            : $"foreign key over {cols} to {target}";

    private static DatabaseDeleteAction ActionOf(ForeignKeyDeleteRule rule) =>
        rule switch
        {
            ForeignKeyDeleteRule.Delete => DatabaseDeleteAction.Cascade,
            ForeignKeyDeleteRule.Null => DatabaseDeleteAction.SetNull,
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
        IEqualityComparer<string> columnComparer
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
            && expected.SetNullColumns.ToHashSet(columnComparer).SetEquals(actual.SetNullColumns);
    }

    private static bool ColumnsMatch(
        EquatableArray<ForeignKeyColumn> expected,
        IReadOnlyList<ForeignKeyColumn> actual,
        IEqualityComparer<string> comparer
    )
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }

        var remaining = actual.ToList();

        foreach (var pair in expected)
        {
            var index = remaining.FindIndex(x =>
                comparer.Equals(x.Column, pair.Column)
                && comparer.Equals(x.Referenced, pair.Referenced)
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
