using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>A script, or why none is written.</summary>
internal sealed record ScriptReport(string? Script, MigrationRefusal? Refusal);

/// <summary>
/// The SQL of migrations, for who applies them with another tool: <c>status</c> then works. It chooses them, or says
/// why none is written; the database writes the text.
/// </summary>
internal static class MigrationScript
{
    /// <param name="sequence">Every migration of the directory, with the database that the script is for.</param>
    /// <param name="toolVersion">What the history records.</param>
    /// <param name="from">The number of the first migration of the script.</param>
    /// <param name="to">The number of the last one.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may be in it.</param>
    /// <param name="historySchema">The schema of the history; the default one when not given.</param>
    /// <param name="migrationsDirectory">The directory as it was named, or null for the default one.</param>
    public static ScriptReport Write(
        MigrationSequence sequence,
        string toolVersion,
        int from = 1,
        int to = int.MaxValue,
        bool allowDestructive = false,
        HistorySchema? historySchema = null,
        string? migrationsDirectory = null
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

        var unscriptable = chosen
            .Select(x => migrations[x])
            .SelectMany(x => x.Statements.Select(y => (x.File.Label, y.Unscriptable)))
            .FirstOrDefault(x => x.Unscriptable is not null);

        var refusal =
            schema.RefusalOf(migrations)
            ?? chosen.Select(x => migrations[x].Unwritable).FirstOrDefault(x => x is not null)
            ?? (destructive is null ? null : MigrationRefusal.Destructive(destructive))
            ?? (
                unscriptable.Unscriptable is null
                    ? null
                    : MigrationRefusal.Of(
                        DiagnosticDescriptors.NoSqlForDatabase,
                        unscriptable.Label,
                        unscriptable.Unscriptable
                    )
            );

        if (refusal is not null)
        {
            return new ScriptReport(null, refusal);
        }

        var externals = ExternalsOf(sequence, [.. chosen.Select(x => migrations[x])]);

        var scripted = chosen
            .Select(
                (x, i) =>
                    new ScriptedMigration(
                        migrations[x],
                        x == 0 ? null : migrations[x - 1],
                        i == 0 ? externals.BeforeAll : externals.DeclaredBy(migrations[x].File.Name)
                    )
            )
            .ToList();

        return new ScriptReport(
            sequence.Database.ScriptText(schema, migrationsDirectory).Write(scripted, toolVersion),
            null
        );
    }

    // What the migrations after it declare is not asked for, though the database may be past those of the script.
    private static ExternalQuestions ExternalsOf(
        MigrationSequence sequence,
        IReadOnlyList<PreparedMigration> chosen
    ) =>
        chosen.Count == 0
            ? ExternalQuestions.None
            : sequence.Externals.Before(chosen, last: chosen[^1]);
}
