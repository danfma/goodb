using System.Globalization;
using System.Text;
using Goodb.Migrations.Changes.PostgreSql;

namespace Goodb.Migrations.Applying;

/// <summary>A script, or why none is written.</summary>
internal sealed record ScriptReport(string? Script, MigrationRefusal? Refusal);

/// <summary>
/// The SQL of migrations for PostgreSQL, for who applies them with another tool: <c>status</c> then works. Each block
/// records its migration first, so that run a second time, or without the one before it, its transaction is aborted
/// and nothing of it takes effect, also in a tool that goes on after an error.
/// </summary>
internal static class MigrationScript
{
    private const string Saved = "goodb.search_path";

    /// <param name="sequence">Every migration of the directory.</param>
    /// <param name="toolVersion">What the history records.</param>
    /// <param name="from">The number of the first migration of the script.</param>
    /// <param name="to">The number of the last one.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may be in it.</param>
    public static ScriptReport Write(
        MigrationSequence sequence,
        string toolVersion,
        int from = 1,
        int to = int.MaxValue,
        bool allowDestructive = false
    )
    {
        var migrations = sequence.Migrations;

        var chosen = Enumerable
            .Range(0, migrations.Count)
            .Where(x => migrations[x].File.Number >= from && migrations[x].File.Number <= to)
            .ToList();

        var refused = chosen
            .Select(x => migrations[x])
            .FirstOrDefault(x => x.Drops.Count > 0 && !allowDestructive);

        if (refused is not null)
        {
            return new ScriptReport(null, MigrationRefusal.Destructive(refused));
        }

        // What a person wrote may change the search path, which the next block must not inherit: an apply gives each
        // migration a session of its own.
        var savesPath = chosen.Any(x => migrations[x].Statements.Any(y => y.IsAsWritten));
        var script = new StringBuilder();

        Line(script, "-- Migrations of Goodb, for PostgreSQL.");
        Line(script, "SET standard_conforming_strings = on;");
        Line(script, HistoryTable.Unqualified.Creation + ";");

        if (savesPath)
        {
            Line(script, Setting(Saved, "current_setting('search_path')"));
        }

        foreach (var index in chosen)
        {
            var previous = index == 0 ? null : migrations[index - 1];
            Block(script, migrations[index], previous, toolVersion);
        }

        return new ScriptReport(script.ToString(), null);
    }

    private static void Block(
        StringBuilder script,
        PreparedMigration migration,
        PreparedMigration? previous,
        string toolVersion
    )
    {
        var history = HistoryTable.Unqualified;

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

        if (previous is not null)
        {
            Line(script, Guard(previous.File.Name.Value));
        }

        if (migration.RunsInTransaction)
        {
            Line(script, record);
        }

        foreach (var statement in migration.Statements)
        {
            Line(script, statement.Terminated);
        }

        var restoresPath = migration.Statements.Any(x => x.IsAsWritten);

        if (migration.RunsInTransaction)
        {
            Line(script, "COMMIT;");
        }

        if (restoresPath)
        {
            Line(script, Setting("search_path", $"current_setting('{Saved}')"));
        }

        // Without a transaction the record is last, and goes where the history is: after the path is restored.
        if (!migration.RunsInTransaction)
        {
            Line(script, record);
        }
    }

    // The name is of the letters of a migration, so it stands in a literal and in a message as it is.
    private static string Guard(string previous) =>
        CatalogLookups.Block(
            $"BEGIN IF NOT EXISTS (SELECT 1 FROM \"{HistoryTable.Name}\" WHERE \"name\" = '{previous}') "
                + $"THEN RAISE EXCEPTION '{previous} has to be applied first'; END IF; END"
        ) + ";";

    private static string Setting(string name, string value) =>
        CatalogLookups.Block(
            string.Create(
                CultureInfo.InvariantCulture,
                $"BEGIN PERFORM set_config('{name}', {value}, false); END"
            )
        ) + ";";

    // The line ends of a script are those of a migration file, whatever the system that writes it.
    private static void Line(StringBuilder script, string text) => script.Append(text).Append('\n');
}
