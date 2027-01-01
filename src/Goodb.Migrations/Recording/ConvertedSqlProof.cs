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
internal sealed class ConvertedSqlProof(IMigrationDatabase database, EmptyDatabase? emptyDatabase)
{
    /// <summary>Compares the SQL of each record whose file has another hash, where the record has any.</summary>
    /// <param name="records">The history, in order.</param>
    /// <param name="ordered">The migrations of the files, replayed in the order of the history.</param>
    /// <param name="changed">The records whose file has another hash.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<SqlComparison> CompareAsync(
        IReadOnlyList<HistoryRecord> records,
        IReadOnlyList<PreparedMigration> ordered,
        IReadOnlyList<HistoryRecord> changed,
        CancellationToken cancellationToken
    )
    {
        var migrations = ordered.ToDictionary(x => x.File.Name);

        var unwritable = changed
            .Select(x => migrations[x.Name].Unwritable)
            .FirstOrDefault(x => x is not null);

        if (unwritable is not null)
        {
            return SqlComparison.Refused(unwritable);
        }

        var compared = changed
            .Where(x => !x.IsWithoutSql)
            .Select(x => x with { Sql = Compared(x.Sql) })
            .ToList();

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

        var suspects = compared.Where(x => x.Sql != Compared(migrations[x.Name].Sql)).ToList();

        if (suspects.Count == 0)
        {
            return new SqlComparison(Refusal: null, []);
        }

        if (emptyDatabase is null)
        {
            return new SqlComparison(
                Refusal: null,
                [
                    .. suspects.Select(x =>
                        DifferingFrom(x.Sql, migrations[x.Name], migrations[x.Name].Sql)
                    ),
                ]
            );
        }

        var written = await RunOnEmptyAsync(
                [.. records.Select(x => migrations[x.Name])],
                suspects,
                cancellationToken
            )
            .ConfigureAwait(false);

        return ComparisonWith(written, suspects, migrations);
    }

    private SqlComparison ComparisonWith(
        IReadOnlyDictionary<MigrationName, Written> written,
        IReadOnlyList<HistoryRecord> suspects,
        Dictionary<MigrationName, PreparedMigration> migrations
    )
    {
        var differing = new List<DifferingSql>();

        foreach (var record in suspects)
        {
            var migration = migrations[record.Name];
            var (sql, failure, cited) = written.GetValueOrDefault(record.Name);

            if (sql is null)
            {
                return SqlComparison.Refused(
                    Refusal(
                        $"Nothing was recorded: what {migration.File.Label} runs could not be compared with what it ran. "
                            + failure
                    ) with
                    {
                        Cited = cited ?? [],
                    }
                );
            }

            // What a person wrote is in what ran, in the form in which both are compared: what is left out of the comparison cannot hide a change of it.
            var isOfAnother = WrittenByAPerson(migration)
                .Any(x => !record.Sql.Contains(x, StringComparison.Ordinal));

            var isSame =
                database.WithoutWhatRowsSay(Compared(sql))
                == database.WithoutWhatRowsSay(record.Sql);

            if (isOfAnother || !isSame)
            {
                // A record without the removal could never be proven again, as it would not show what the file removes.
                if (UnshownRemovalOf(migration, Compared(sql)) is { } name)
                {
                    return Refused(
                        $"Nothing was recorded: {migration.File.Label} removes the constraint \"{name}\" by its name, which "
                            + "no migration makes, so a run on an empty database does not show that removal. Look at "
                            + "what changed in the file, and record it by hand."
                    );
                }

                differing.Add(DifferingFrom(record.Sql, migration, sql, showsAll: isOfAnother));
            }
        }

        return new SqlComparison(Refusal: null, differing);
    }

    // What a run of each records, up to the last that is asked for; and why the rest could not be run.
    private async ValueTask<IReadOnlyDictionary<MigrationName, Written>> RunOnEmptyAsync(
        IReadOnlyList<PreparedMigration> recorded,
        IReadOnlyList<HistoryRecord> asked,
        CancellationToken cancellationToken
    )
    {
        var written = new Dictionary<MigrationName, Written>();
        var left = asked.Select(x => x.Name).ToHashSet();

        await using var source = emptyDatabase!();

        await using var held = await database
            .HoldEmptyAsync(source, cancellationToken)
            .ConfigureAwait(false);

        var last = default(Written);

        foreach (var migration in recorded)
        {
            // What comes after one that failed is not run, and says the same.
            if (last.Failure is null)
            {
                last = await WrittenByAsync(held, migration, cancellationToken)
                    .ConfigureAwait(false);
            }

            written[migration.File.Name] = last;
            left.Remove(migration.File.Name);

            if (left.Count == 0)
            {
                break;
            }
        }

        return written;
    }

    private async ValueTask<Written> WrittenByAsync(
        IRunLock held,
        PreparedMigration migration,
        CancellationToken cancellationToken
    )
    {
        try
        {
            // As 'apply' does, so that nothing that one left in the session is there for the next.
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            var sql = await RunAsync(held.Session, migration, cancellationToken)
                .ConfigureAwait(false);

            return new Written(sql, Failure: null, Cited: null);
        }
        catch (Exception exception)
            when (exception is DbException or StatementRefusedException or InvalidOperationException
            )
        {
            return new Written(
                Sql: null,
                $"{migration.File.Label} could not be run on an empty database, to see what it writes: "
                    + exception.Message,
                (exception as StatementRefusedException)?.Cited
            );
        }
    }

    // The SQL that a record of this run would have.
    private async ValueTask<string> RunAsync(
        IDbSession session,
        PreparedMigration migration,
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

        var run = new MigrationStatements(session, statements);

        foreach (var statement in migration.Statements)
        {
            await run.RunAsync(statement, cancellationToken).ConfigureAwait(false);
        }

        if (migration.RunsInTransaction)
        {
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            await statements.AfterTransactionAsync(session).ConfigureAwait(false);
        }

        return run.Sql;
    }

    // A removal by name that the record does not have was skipped, is of a rebuild, or was written into the file later.
    // Each needs a drop of its own, of its table, that the tool wrote: what a person wrote shows none.
    private string? UnshownRemovalOf(PreparedMigration migration, string applied)
    {
        // The longest first: a short text that ends a longer one would leave the rest of it as the tool's.
        var ofTheTool = WrittenByAPerson(migration)
            .OrderByDescending(x => x.Length)
            .Aggregate(applied, (left, x) => left.Replace(x, "\n", StringComparison.Ordinal));

        // With its ';', so that a name is not taken for the start of another one.
        return migration
            .Statements.SelectMany(x => x.RemovedByName)
            .GroupBy(x => x.Drop, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(x =>
                Regex.Count(
                    ofTheTool,
                    Regex.Escape(x.Key + ";"),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                ) < x.Count()
            )
            ?.First()
            .Name;
    }

    // What is in the record as the file says it: the statements of the 'sql' blocks and the data statements.
    private IEnumerable<string> WrittenByAPerson(PreparedMigration migration) =>
        migration
            .Statements.Where(x => x.IsAsWritten || x is DataSql)
            .Select(x => Compared(x.Terminated));

    // With 'showsAll', also what the rows decide, which a change of a person may look like.
    private DifferingSql DifferingFrom(
        string applied,
        PreparedMigration migration,
        string sql,
        bool showsAll = false
    )
    {
        var ofFile = Compared(sql);

        var differences = showsAll
            ? StatementDifferences.Between(applied, ofFile)
            : StatementDifferences.Between(
                database.WithoutWhatRowsSay(applied),
                database.WithoutWhatRowsSay(ofFile)
            );

        return new DifferingSql(migration.File, sql, differences);
    }

    // The line ends are those of the checkout, so every SQL is compared with a CRLF read as a LF, as the hash is.
    private string Compared(string sql) => database.WithJoinedCoalesce(LineEnds.AsLineFeeds(sql));

    private static SqlComparison Refused(string why) => SqlComparison.Refused(Refusal(why));

    private static MigrationRefusal Refusal(string why) =>
        MigrationRefusal.Of(DiagnosticDescriptors.BaselineRefused, why);

    // The SQL that a run on the empty database records, or why there is none.
    private readonly record struct Written(
        string? Sql,
        string? Failure,
        IReadOnlyList<string>? Cited
    );
}
