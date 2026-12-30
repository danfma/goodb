using System.Data.Common;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Recording;

/// <summary>
/// Whether a converted file changes nothing of what its migration did: the SQL that the history keeps of it has to be
/// the SQL of the file for that database (<c>mark --converted</c>).
/// </summary>
/// <param name="database">The kind of database of the history.</param>
/// <param name="emptyDatabase">
/// Where the files are run to be compared, when what runs depends on what the database holds; null when it does not.
/// </param>
internal sealed class ConvertedSqlProof(
    IMigrationDatabase database,
    Func<IDataSource>? emptyDatabase
)
{
    // The highest number that a table gave, which a rebuild keeps: it is of the rows, and no file says it.
    private static readonly Regex KeptNumber = new(
        @";\n(?:UPDATE main\.sqlite_sequence SET seq = max\(seq, \d+\) WHERE name = '(?:[^']|'')*' COLLATE NOCASE"
            + @"|INSERT INTO main\.sqlite_sequence \(name, seq\) SELECT '(?:[^']|'')*', \d+ WHERE NOT EXISTS "
            + @"\(SELECT 1 FROM main\.sqlite_sequence WHERE name = '(?:[^']|'')*' COLLATE NOCASE\))(?=;)",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>Why the hashes are not written, or null.</summary>
    /// <param name="records">The history, in order.</param>
    /// <param name="ordered">The migrations of the files, replayed in the order of the history.</param>
    /// <param name="changed">The records whose file has another hash.</param>
    /// <param name="accepted">The names of those without SQL that are taken as they are.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<MigrationRefusal?> RefusalAsync(
        IReadOnlyList<HistoryRecord> records,
        IReadOnlyList<PreparedMigration> ordered,
        IReadOnlyList<HistoryRecord> changed,
        IReadOnlySet<MigrationName?> accepted,
        CancellationToken cancellationToken
    )
    {
        var migrations = ordered.ToDictionary(x => x.File.Name);

        var unwritable = changed
            .Select(x => migrations[x.Name].Unwritable)
            .FirstOrDefault(x => x is not null);

        if (unwritable is not null)
        {
            return unwritable;
        }

        var unproven = changed
            .Where(x => x.IsWithoutSql && !accepted.Contains(x.Name))
            .Select(x => x.Name.Value)
            .ToList();

        if (unproven.Count > 0)
        {
            return Refused(
                $"Nothing was recorded. These were recorded without SQL, by 'mark' or 'baseline', so nothing shows that "
                    + $"their files changed nothing: {string.Join(", ", unproven)}. Look at what changed in them, and "
                    + $"take them as they are with '--accept {string.Join(",", unproven)}'."
            );
        }

        var compared = changed.Where(x => !x.IsWithoutSql).ToList();

        var unshown = compared
            .Select(x => (Record: x, Name: UnshownRemovalOf(migrations[x.Name], x.Sql)))
            .FirstOrDefault(x => x.Name is not null);

        if (unshown.Name is not null)
        {
            return Refused(
                $"Nothing was recorded: {migrations[unshown.Record.Name].File.Label} removes the constraint "
                    + $"\"{unshown.Name}\" by its name, and the SQL that was applied does not show that it did, so nothing "
                    + "shows that the file said so then. Look at what changed in it, and record it by hand."
            );
        }

        var differing = compared.Where(x => x.Sql != migrations[x.Name].Sql).ToList();

        if (differing.Count == 0)
        {
            return null;
        }

        var written = emptyDatabase is null
            ? null
            : await RunOnEmptyAsync(
                    [.. records.Select(x => migrations[x.Name])],
                    differing,
                    cancellationToken
                )
                .ConfigureAwait(false);

        foreach (var record in differing)
        {
            var migration = migrations[record.Name];

            if (written is null)
            {
                return Differs(migration, record.Sql, migration.Sql);
            }

            var (sql, failure) = written.GetValueOrDefault(record.Name);

            if (sql is null)
            {
                return Refused(
                    $"Nothing was recorded: what {migration.File.Label} runs could not be compared with what it ran. "
                        + failure
                );
            }

            // What a person wrote is in what ran as it is: what is left out of the comparison cannot hide a change of it.
            var isOfAnother = migration.Statements.Any(x =>
                (x.IsAsWritten || x is DataSql)
                && !record.Sql.Contains(x.Terminated, StringComparison.Ordinal)
            );

            if (isOfAnother || Comparable(sql) != Comparable(record.Sql))
            {
                return Differs(migration, record.Sql, sql);
            }
        }

        return null;
    }

    // A removal by name that the record does not have was skipped, is of a rebuild, or was written into the file later.
    private static string? UnshownRemovalOf(PreparedMigration migration, string applied) =>
        migration
            .Statements.SelectMany(x => x.RemovedByName)
            .FirstOrDefault(x =>
                !applied.Contains(
                    $"DROP CONSTRAINT \"{x.Replace("\"", "\"\"")}\"",
                    StringComparison.OrdinalIgnoreCase
                )
            );

    private static string Comparable(string sql) => KeptNumber.Replace(sql, string.Empty);

    // What a run of each records, up to the last that is asked for; and why the rest could not be run.
    private async ValueTask<
        IReadOnlyDictionary<MigrationName, (string? Sql, string? Failure)>
    > RunOnEmptyAsync(
        IReadOnlyList<PreparedMigration> recorded,
        IReadOnlyList<HistoryRecord> asked,
        CancellationToken cancellationToken
    )
    {
        var written = new Dictionary<MigrationName, (string? Sql, string? Failure)>();
        var left = asked.Select(x => x.Name).ToHashSet();

        await using var source = emptyDatabase!();

        await using var held = await database
            .LockAsync(source, cancellationToken)
            .ConfigureAwait(false);

        var failure = default(string);

        foreach (var migration in recorded)
        {
            var ran = new List<string>();

            if (failure is null)
            {
                try
                {
                    // As 'apply' does, so that nothing that one left in the session is there for the next.
                    await held.ResetAsync(cancellationToken).ConfigureAwait(false);

                    await RunAsync(held.Session, migration, ran, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                    when (exception
                            is DbException
                                or StatementRefusedException
                                or InvalidOperationException
                    )
                {
                    failure =
                        $"{migration.File.Label} could not be run on an empty database, to see what it writes: "
                        + exception.Message;
                }
            }

            written[migration.File.Name] = (
                failure is null ? string.Join('\n', ran) : null,
                failure
            );

            left.Remove(migration.File.Name);

            if (left.Count == 0)
            {
                break;
            }
        }

        return written;
    }

    private async ValueTask RunAsync(
        IDbSession session,
        PreparedMigration migration,
        List<string> ran,
        CancellationToken cancellationToken
    )
    {
        var statements = database.ExecutionOfAMigration(migration);

        // As a run does it: the foreign keys are turned off where a transaction is begun.
        if (migration.RunsInTransaction)
        {
            await statements
                .BeforeTransactionAsync(session, cancellationToken)
                .ConfigureAwait(false);

            await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        }

        await statements
            .PrepareSessionAsync(session, migration.RunsInTransaction, cancellationToken)
            .ConfigureAwait(false);

        foreach (var statement in migration.Statements)
        {
            var execution = await statements
                .ExecuteAsync(session, statement, cancellationToken)
                .ConfigureAwait(false);

            // As the record of a run has it.
            if (execution.Rewritten != string.Empty)
            {
                ran.Add(execution.Rewritten is { } said ? said + ";" : statement.Terminated);
            }
        }

        if (migration.RunsInTransaction)
        {
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            await statements.AfterTransactionAsync(session).ConfigureAwait(false);
        }
    }

    private static MigrationRefusal Differs(
        PreparedMigration migration,
        string applied,
        string converted
    )
    {
        var before = Comparable(applied).Split(";\n");
        var after = Comparable(converted).Split(";\n");
        var at = 0;

        while (at < before.Length && at < after.Length && before[at] == after[at])
        {
            at++;
        }

        return Refused(
            $"Nothing was recorded: {migration.File.Label} does not run what it ran. The first statement that differs "
                + $"is, as applied:\n  {Shown(before, at)}\nand, of the file now:\n  {Shown(after, at)}\n"
                + "A converted file changes nothing: restore the file, and write a new migration for a change."
        );
    }

    private static string Shown(string[] statements, int at) =>
        at < statements.Length ? statements[at] : "(no statement)";

    private static MigrationRefusal Refused(string why) =>
        MigrationRefusal.Of(DiagnosticDescriptors.BaselineRefused, why);
}
