using System.Text;
using Goodb.Migrations.Changes.PostgreSql;

namespace Goodb.Migrations.Applying;

/// <summary>A script, or why none is written.</summary>
internal sealed record ScriptReport(string? Script, MigrationRefusal? Refusal);

/// <summary>
/// The SQL of migrations for PostgreSQL, for who applies them with another tool: <c>status</c> then works. The script
/// takes the lock of the database, and each block begins as a session of its own and records its migration first, so
/// that run a second time, or without the one before it, its transaction is aborted and nothing of it takes effect,
/// also in a tool that goes on after an error.
/// </summary>
internal static class MigrationScript
{
    private const string ReadStringsAsStandard = "SET standard_conforming_strings = on;";

    /// <param name="sequence">Every migration of the directory.</param>
    /// <param name="toolVersion">What the history records.</param>
    /// <param name="from">The number of the first migration of the script.</param>
    /// <param name="to">The number of the last one.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may be in it.</param>
    /// <param name="historySchema">The schema of the history; the default one when not given.</param>
    public static ScriptReport Write(
        MigrationSequence sequence,
        string toolVersion,
        int from = 1,
        int to = int.MaxValue,
        bool allowDestructive = false,
        HistorySchema? historySchema = null
    )
    {
        var migrations = sequence.Migrations;
        var schema = historySchema ?? HistorySchema.Default;

        var chosen = Enumerable
            .Range(0, migrations.Count)
            .Where(x => migrations[x].File.Number >= from && migrations[x].File.Number <= to)
            .ToList();

        var destructive = chosen
            .Select(x => migrations[x])
            .FirstOrDefault(x => x.Drops.Count > 0 && !allowDestructive);

        var refusal =
            MigrationRefusal.InTheSchemaOfTheHistory(migrations, schema)
            ?? chosen.Select(x => migrations[x].Unwritable).FirstOrDefault(x => x is not null)
            ?? (destructive is null ? null : MigrationRefusal.Destructive(destructive));

        if (refusal is not null)
        {
            return new ScriptReport(null, refusal);
        }

        var history = new HistoryTable(schema);
        var script = new StringBuilder();

        Line(script, "-- Migrations of Goodb, for PostgreSQL.");
        Line(script, ReadStringsAsStandard);
        // The wait is one statement, which may take as long as the run that holds the lock.
        Line(script, "SET statement_timeout = 0;");
        Line(script, DatabaseLock.WaitForIt + ";");
        Line(script, HistoryTable.RefusalOfAnOlderHistory + ";");
        Line(script, history.Creation + ";");

        foreach (var index in chosen)
        {
            var previous = index == 0 ? null : migrations[index - 1];
            Block(script, history, migrations[index], previous, toolVersion);
        }

        Line(script, string.Empty);
        Line(script, DatabaseLock.GiveItUp + ";");

        return new ScriptReport(script.ToString(), null);
    }

    private static void Block(
        StringBuilder script,
        HistoryTable history,
        PreparedMigration migration,
        PreparedMigration? previous,
        string toolVersion
    )
    {
        var record =
            history.Insertion(
                CatalogLookups.Literal(migration.File.Name.Value),
                CatalogLookups.Literal(migration.Hash.Value),
                CatalogLookups.Literal(toolVersion),
                CatalogLookups.Literal(HistoryTable.NameOf(RecordedBy.Script)),
                CatalogLookups.Literal(migration.Sql)
            ) + ";";

        Line(script, string.Empty);
        Line(script, $"-- {migration.File.Label}  {migration.Hash.Value}");

        foreach (var note in migration.Notes)
        {
            Line(script, $"-- {note}");
        }

        Reset(script);

        if (migration.RunsInTransaction)
        {
            Line(script, "BEGIN;");
        }
        else
        {
            Line(
                script,
                "-- Without a transaction: stop at the first error (psql -v ON_ERROR_STOP=1), or the statements below"
            );

            Line(script, "-- run although one before them failed, and the migration is recorded.");
        }

        Line(script, HistoryTable.RefusalOfAnOlderHistory + ";");
        Line(script, LockGuard());

        // A transaction is stopped by its record, which goes first. Without one the record goes last, too late.
        if (!migration.RunsInTransaction)
        {
            Line(script, OwnGuard(history, migration.File.Name.Value));
        }

        if (previous is not null)
        {
            Line(script, Guard(history, previous.File.Name.Value));
        }

        if (migration.RunsInTransaction)
        {
            Line(script, record);
        }

        foreach (var statement in migration.Statements)
        {
            Line(script, statement.Terminated);
        }

        if (migration.RunsInTransaction)
        {
            Line(script, "COMMIT;");

            return;
        }

        // The record is written by who runs the script, whatever the migration set in the session.
        Reset(script);
        Line(script, record);
    }

    private static void Reset(StringBuilder script)
    {
        foreach (var statement in SessionReset.Statements)
        {
            Line(script, statement + ";");
        }

        Line(script, ReadStringsAsStandard);
    }

    private static string LockGuard() =>
        CatalogLookups.Block(
            $"BEGIN IF NOT {DatabaseLock.IsHeldHere} "
                + "THEN RAISE EXCEPTION 'the lock of the database is not held'; END IF; END"
        ) + ";";

    private static string OwnGuard(HistoryTable history, string name) =>
        CatalogLookups.Block(
            $"BEGIN IF EXISTS (SELECT 1 FROM {history.Qualified} WHERE \"name\" = '{name}') "
                + $"THEN RAISE EXCEPTION '{name} is applied already'; END IF; END"
        ) + ";";

    // The name is of the letters of a migration, so it stands in a literal and in a message as it is.
    private static string Guard(HistoryTable history, string previous) =>
        CatalogLookups.Block(
            $"BEGIN IF NOT EXISTS (SELECT 1 FROM {history.Qualified} WHERE \"name\" = '{previous}') "
                + $"THEN RAISE EXCEPTION '{previous} has to be applied first'; END IF; END"
        ) + ";";

    // The line ends of a script are those of a migration file, whatever the system that writes it.
    private static void Line(StringBuilder script, string text) => script.Append(text).Append('\n');
}
