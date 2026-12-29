using System.Data.Common;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Makes the alteration of a table as the database that it is made on asks: in place, or with a rebuild where no
/// statement gives the table that is asked for.
/// </summary>
internal sealed class SqliteTableAlterer(SqliteCatalog catalog, SqliteAlteration alteration)
{
    private const string Savepoint = "goodb_alter";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private readonly string _name = alteration.Table;

    /// <summary>Whether the table was rebuilt.</summary>
    public bool IsRebuilt { get; private set; }

    /// <returns>The SQL that ran.</returns>
    public async ValueTask<string> RunAsync(CancellationToken cancellationToken)
    {
        var sql = await catalog.TableSqlAsync(_name, cancellationToken).ConfigureAwait(false);

        if (sql is null)
        {
            throw SqliteTableGuard.Lost(_name, "is not there");
        }

        var real = SqliteTableDefinition
            .Of(sql)
            .Against(
                SqliteTableGuard.Declared(
                    _name,
                    alteration.Change.Before with
                    {
                        ForeignKeys = alteration.Change.KeysInDatabase,
                    }
                ),
                SqliteTableGuard.Declared(_name, alteration.Change.After)
            );

        var steps = await MustRebuildAsync(real, cancellationToken).ConfigureAwait(false)
            ? null
            : InPlace(real);

        if (steps is not null && await TryAsync(steps, cancellationToken).ConfigureAwait(false))
        {
            return string.Join(";\n", steps.Select(x => x.Sql));
        }

        IsRebuilt = true;

        return await new SqliteRebuild(catalog, alteration)
            .RunAsync(real, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<bool> MustRebuildAsync(
        SqliteTableDefinition real,
        CancellationToken cancellationToken
    )
    {
        var isIndexRemovedByName = real.Rules.Any(x =>
            x.Kind is SqliteRuleKind.PrimaryKey or SqliteRuleKind.Unique && IsRemovedByName(x.Name)
        );

        if (alteration.MustRebuild || isIndexRemovedByName)
        {
            return true;
        }

        // A column whose default is computed for each row is added in place to a table without rows alone.
        if (alteration.AddedWithComputedDefault.Count == 0)
        {
            return false;
        }

        var hasRows = await catalog
            .NumberAsync(
                $"SELECT EXISTS (SELECT 1 FROM {Renderer.Quote(_name)})",
                cancellationToken
            )
            .ConfigureAwait(false);

        return hasRows != 0;
    }

    // The statements in place, with the names that the database has for the constraints; null when one has no name
    // that a statement can tell it by, or when it may be in what was not understood of the table, as a key with
    // 'ON DELETE CASCADE': it cannot be said then that it is not there, and the rebuild refuses such a table.
    private List<SqliteStep>? InPlace(SqliteTableDefinition real)
    {
        if (real.Unknown.Count > 0 && RemovesWhatIsNotFound(real))
        {
            return null;
        }

        var steps = new List<SqliteStep>();

        steps.AddRange(
            real.Rules.Where(x =>
                    x.Kind is SqliteRuleKind.Check or SqliteRuleKind.ForeignKey
                    && IsRemovedByName(x.Name)
                )
                .Select(x => Drop(x.Name!) with { Kind = DropOf(x.Kind), Name = x.Name })
        );

        foreach (var step in alteration.Steps)
        {
            if (step.Kind == SqliteStepKind.DropCheck)
            {
                // A check that is not there, or that is removed by its name already, is skipped.
                if (real.Rules.Any(x => IsNamed(x, step.Name!)) && !IsRemovedByName(step.Name))
                {
                    steps.Add(step);
                }
            }
            else if (step.Kind == SqliteStepKind.DropForeignKey)
            {
                // A key that is not there is skipped.
                var there = real.Rules.Where(x => IsTheKey(x, step)).ToList();

                if (there.Any(x => x.Name is null))
                {
                    return null;
                }

                steps.AddRange(
                    there
                        .Where(x => !IsRemovedByName(x.Name))
                        .Select(x => step with { Sql = Drop(x.Name!).Sql, Name = x.Name })
                );
            }
            else
            {
                steps.Add(step);
            }
        }

        return steps;
    }

    // False when SQLite does not drop a constraint (it does not document that of a foreign key), or takes something else:
    // nothing of the steps then stays.
    private async ValueTask<bool> TryAsync(
        IReadOnlyList<SqliteStep> steps,
        CancellationToken cancellationToken
    )
    {
        await catalog
            .ExecuteAsync("SAVEPOINT " + Savepoint, cancellationToken)
            .ConfigureAwait(false);

        foreach (var step in steps)
        {
            if (step.Kind is SqliteStepKind.DropForeignKey or SqliteStepKind.DropCheck)
            {
                if (await DropsItAloneAsync(step, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                await catalog
                    .ExecuteAsync(
                        $"ROLLBACK TO {Savepoint}; RELEASE {Savepoint}",
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                return false;
            }

            try
            {
                await catalog.ExecuteAsync(step.Sql, cancellationToken).ConfigureAwait(false);
            }
            catch (DbException failure)
                when (step.Refusal is { } rows && SqliteRefusals.IsOfRows(failure))
            {
                throw new StatementRefusedException(
                    DiagnosticDescriptors.ExistingRowsRefuse,
                    $"{rows.Problem} {rows.Query}"
                );
            }
            catch (DbException failure) when (step.Kind == SqliteStepKind.DropColumn)
            {
                throw SqliteTableGuard.Lost(
                    _name,
                    $"cannot have the column \"{step.Column}\" dropped: {failure.Message}"
                );
            }
        }

        await catalog.ExecuteAsync("RELEASE " + Savepoint, cancellationToken).ConfigureAwait(false);

        return true;
    }

    // Whether the statement ran and took the constraint, and nothing else: SQLite takes the first of a name, which may
    // be a check, or the NOT NULL of a column.
    private async ValueTask<bool> DropsItAloneAsync(
        SqliteStep step,
        CancellationToken cancellationToken
    )
    {
        var before = await DefinitionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await catalog.ExecuteAsync(step.Sql, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            return false;
        }

        var after = await DefinitionAsync(cancellationToken).ConfigureAwait(false);

        var expected = before
            .Rules.Where(x => !IsNamed(x, step.Name!) || DropOf(x.Kind) != step.Kind)
            .Select(x => x.Says);

        return before.Columns.SequenceEqual(after.Columns)
            && expected.SequenceEqual(after.Rules.Select(x => x.Says), StringComparer.Ordinal);
    }

    private async ValueTask<SqliteTableDefinition> DefinitionAsync(
        CancellationToken cancellationToken
    )
    {
        var sql = await catalog.TableSqlAsync(_name, cancellationToken).ConfigureAwait(false);

        return SqliteTableDefinition.Of(sql!);
    }

    private SqliteStep Drop(string name) =>
        new($"ALTER TABLE {Renderer.Quote(_name)} DROP CONSTRAINT {Renderer.Quote(name)}");

    private bool RemovesWhatIsNotFound(SqliteTableDefinition real) =>
        alteration.Change.RemovedByName.Any(x => !real.Rules.Any(y => IsNamed(y, x)))
        || alteration.Steps.Any(x =>
            x.Kind switch
            {
                SqliteStepKind.DropCheck => !real.Rules.Any(y => IsNamed(y, x.Name!)),
                SqliteStepKind.DropForeignKey => !real.Rules.Any(y => IsTheKey(y, x)),
                _ => false,
            }
        );

    private bool IsRemovedByName(string? name) =>
        name is not null
        && alteration.Change.RemovedByName.Any(x => SqliteNameComparer.Instance.Equals(x, name));

    private static bool IsNamed(SqliteRule rule, string name) =>
        rule.Name is { } own && SqliteNameComparer.Instance.Equals(own, name);

    private static SqliteStepKind DropOf(SqliteRuleKind kind) =>
        kind switch
        {
            SqliteRuleKind.ForeignKey => SqliteStepKind.DropForeignKey,
            SqliteRuleKind.Check => SqliteStepKind.DropCheck,
            _ => SqliteStepKind.Other,
        };

    private static bool IsTheKey(SqliteRule rule, SqliteStep step)
    {
        if (
            rule.Kind != SqliteRuleKind.ForeignKey
            || rule.Columns.Count != step.KeyColumns!.Count
            || rule.DeleteRule != step.DeleteRule
        )
        {
            return false;
        }

        var prefix = SqliteNameComparer.Fold(step.Target!) + " (";

        if (
            !rule.Target!.StartsWith(prefix, StringComparison.Ordinal) || !rule.Target.EndsWith(')')
        )
        {
            return false;
        }

        var actualTargets = rule.Target[prefix.Length..^1].Split(',');

        if (actualTargets.Length != step.TargetColumns!.Count)
        {
            return false;
        }

        var actualPairs = rule.Columns.Zip(actualTargets, static (c, r) => (c, r)).ToHashSet();

        var expectedPairs = step
            .KeyColumns.Zip(
                step.TargetColumns,
                static (c, r) => (SqliteNameComparer.Fold(c), SqliteNameComparer.Fold(r))
            )
            .ToHashSet();

        return actualPairs.SetEquals(expectedPairs);
    }
}
