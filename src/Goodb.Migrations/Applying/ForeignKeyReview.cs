using Goodb.Migrations.Translation;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>The <c>ON DELETE</c> action read from a database catalog (084).</summary>
internal enum DatabaseDeleteAction
{
    NoAction,
    Cascade,
    SetNull,
    SetDefault,
    Restrict,
}

/// <summary>Translates catalog delete-action values to and from <see cref="DatabaseDeleteAction"/> (084).</summary>
internal static class DatabaseDeleteActions
{
    public static DatabaseDeleteAction FromPostgreSqlCode(string code) =>
        code switch
        {
            "c" => DatabaseDeleteAction.Cascade,
            "n" => DatabaseDeleteAction.SetNull,
            "d" => DatabaseDeleteAction.SetDefault,
            "r" => DatabaseDeleteAction.Restrict,
            _ => DatabaseDeleteAction.NoAction,
        };

    public static DatabaseDeleteAction FromSqliteText(string text)
    {
        if (string.Equals(text, "CASCADE", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.Cascade;
        }

        if (string.Equals(text, "SET NULL", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.SetNull;
        }

        if (string.Equals(text, "SET DEFAULT", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.SetDefault;
        }

        if (string.Equals(text, "RESTRICT", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.Restrict;
        }

        return DatabaseDeleteAction.NoAction;
    }

    public static bool Matches(DatabaseDeleteAction actual, ForeignKeyDeleteRule expected) =>
        expected switch
        {
            ForeignKeyDeleteRule.Delete => actual == DatabaseDeleteAction.Cascade,
            ForeignKeyDeleteRule.Null => actual == DatabaseDeleteAction.SetNull,
            _ => actual == DatabaseDeleteAction.NoAction,
        };

    public static string SqlOf(DatabaseDeleteAction action, IReadOnlyList<string> setNullColumns) =>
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
}

/// <summary>One foreign key read from a database catalog (084).</summary>
internal sealed record FoundForeignKey(
    string? Name,
    TableRef Target,
    IReadOnlyList<ForeignKeyColumn> Columns,
    DatabaseDeleteAction Action,
    IReadOnlyList<string> SetNullColumns
);

/// <summary>The foreign keys read from a database catalog for one table, with the dialect's naming rules (084).</summary>
internal sealed record TableForeignKeys(
    string Table,
    IReadOnlyList<FoundForeignKey> Keys,
    IEqualityComparer<string> NameComparer,
    Func<TableRef, string> FormatTarget,
    Func<TableRef, TableRef> NormalizeExpectedTarget
);

/// <summary>
/// Compares the foreign key delete rules of the applied migrations with those in the database (084).
/// </summary>
internal sealed record ForeignKeyReview(
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
)
{
    public static ForeignKeyReview Empty { get; } = new([], []);

    public IReadOnlyList<string> Notes => [.. Mismatched, .. Warnings];

    public static async ValueTask<ForeignKeyReview> OfAsync(
        ITableLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        CancellationToken cancellationToken
    )
    {
        var mismatched = new List<string>();
        var warnings = new List<string>();

        foreach (var table in source.TablesAfter(applied).Where(x => x.ForeignKeys.Count > 0))
        {
            var found = await catalog
                .ForeignKeysOfAsync(table, cancellationToken)
                .ConfigureAwait(false);

            Compare(table, found, mismatched, warnings);
        }

        return new ForeignKeyReview(mismatched, warnings);
    }

    private static void Compare(
        PhysicalTable table,
        TableForeignKeys found,
        List<string> mismatched,
        List<string> warnings
    )
    {
        foreach (var expected in table.ForeignKeys)
        {
            var definition = expected.Definition;
            var expectedTarget = found.NormalizeExpectedTarget(definition.References);
            var matched = Match(definition, expectedTarget, found);
            var cols = string.Join(", ", definition.Columns.Select(x => $"\"{x.Column}\""));
            var target = found.FormatTarget(definition.References);

            if (definition.DeleteRule != ForeignKeyDeleteRule.None)
            {
                CompareDeclared(definition, matched, found, cols, target, mismatched);
            }
            else if (matched is { Action: not DatabaseDeleteAction.NoAction })
            {
                var actualClause = DatabaseDeleteActions.SqlOf(
                    matched.Action,
                    matched.SetNullColumns
                );

                warnings.Add(
                    $"{found.Table} {KeyLabel(matched, cols, target)} has {actualClause}, "
                        + "which the schema does not declare."
                );
            }
        }
    }

    private static void CompareDeclared(
        ForeignKeyDef definition,
        FoundForeignKey? matched,
        TableForeignKeys found,
        string cols,
        string target,
        List<string> mismatched
    )
    {
        var expectedClause = ExpectedAction(definition);

        if (matched is null)
        {
            mismatched.Add(
                $"{found.Table} has no foreign key over {cols} to {target} with {expectedClause}."
            );

            return;
        }

        if (RuleMatches(definition, matched, found.NameComparer))
        {
            return;
        }

        var actualClause = DatabaseDeleteActions.SqlOf(matched.Action, matched.SetNullColumns);

        mismatched.Add(
            $"{found.Table} {KeyLabel(matched, cols, target)} has {actualClause}, "
                + $"and the schema declares {expectedClause}."
        );
    }

    private static FoundForeignKey? Match(
        ForeignKeyDef definition,
        TableRef expectedTarget,
        TableForeignKeys found
    )
    {
        var candidates = found
            .Keys.Where(x =>
                TargetsMatch(x.Target, expectedTarget, found.NameComparer)
                && ColumnsMatch(definition.Columns, x.Columns, found.NameComparer)
            )
            .ToList();

        return candidates.FirstOrDefault(x => RuleMatches(definition, x, found.NameComparer))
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

    private static string ExpectedAction(ForeignKeyDef key) =>
        key.DeleteRule switch
        {
            ForeignKeyDeleteRule.Delete => "ON DELETE CASCADE",
            ForeignKeyDeleteRule.Null when key.SetNullColumns.Count > 0 =>
                $"ON DELETE SET NULL ({string.Join(", ", key.SetNullColumns)})",
            ForeignKeyDeleteRule.Null => "ON DELETE SET NULL",
            _ => "ON DELETE NO ACTION",
        };

    private static bool RuleMatches(
        ForeignKeyDef expected,
        FoundForeignKey actual,
        IEqualityComparer<string> columnComparer
    )
    {
        if (!DatabaseDeleteActions.Matches(actual.Action, expected.DeleteRule))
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
