using System.Text;
using System.Text.RegularExpressions;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.PostgreSql;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// The script of <see cref="IScriptText"/> for PostgreSQL. It takes the lock of the database, and each block begins as
/// a session of its own and records its migration first, so that run a second time, or without the one before it, its
/// transaction is aborted and nothing of it takes effect, also in a tool that goes on after an error.
/// </summary>
internal sealed class PostgreSqlScriptText(HistorySchema schema, string? migrationsDirectory)
    : IScriptText
{
    private const string SetStringsAsStandard =
        "SET " + PostgreSqlStatementExecution.ReadStringsAsStandard + ";";

    private const string SetRowSecurityOff =
        "SET " + PostgreSqlStatementExecution.DisableRowSecurity + ";";

    private const string SetLocalRowSecurityOff =
        "SET LOCAL " + PostgreSqlStatementExecution.DisableRowSecurity + ";";

    private static readonly Regex LineEnd = new("\r\n|\r|\n", RegexOptions.CultureInvariant);

    public string Write(IReadOnlyList<ScriptedMigration> migrations, string toolVersion)
    {
        var history = new PostgreSqlHistoryTable(schema);
        var refusalOfOlder = history.RefusalOfAnOlderHistory(migrationsDirectory) + ";";
        var script = new StringBuilder();

        Line(script, "-- Migrations of Goodb, for PostgreSQL.");
        Line(script, SetStringsAsStandard);
        // The wait is one statement, which may take as long as the run that holds the lock.
        Line(script, "SET statement_timeout = 0;");
        Line(script, PostgreSqlRunLock.WaitForIt + ";");
        Line(script, refusalOfOlder);
        Line(script, history.Creation + ";");

        foreach (var scripted in migrations)
        {
            Block(script, history, refusalOfOlder, scripted, toolVersion);
        }

        Line(script, string.Empty);
        Line(script, PostgreSqlRunLock.GiveItUp + ";");

        return script.ToString();
    }

    private static void Block(
        StringBuilder script,
        PostgreSqlHistoryTable history,
        string refusalOfOlder,
        ScriptedMigration scripted,
        string toolVersion
    )
    {
        var (migration, previous, externals) = scripted;

        var record =
            history.Insertion(
                PostgreSqlText.Literal(migration.File.Name.Value),
                PostgreSqlText.Literal(migration.Hash.Value),
                PostgreSqlText.Literal(toolVersion),
                PostgreSqlText.Literal(PostgreSqlHistoryTable.NameOf(RecordedBy.Script)),
                PostgreSqlText.Literal(migration.Sql)
            ) + ";";

        Line(script, string.Empty);
        Line(script, $"-- {migration.File.Label}  {migration.Hash.Value}");

        foreach (var note in migration.ScriptNotes)
        {
            Line(script, $"-- {note}");
        }

        Reset(script);

        if (migration.RunsInTransaction)
        {
            Line(script, "BEGIN;");

            if (migration.TouchesRows)
            {
                Line(script, SetLocalRowSecurityOff);
            }
        }
        else
        {
            if (migration.TouchesRows)
            {
                Line(script, SetRowSecurityOff);
            }

            Line(
                script,
                "-- Without a transaction: stop at the first error (psql -v ON_ERROR_STOP=1), or the statements below"
            );

            Line(script, "-- run although one before them failed, and the migration is recorded.");
        }

        Line(script, refusalOfOlder);
        Line(script, LockGuard());

        // A script cannot ask before it begins, as apply does, so each migration that makes a view asks for itself.
        if (migration.Statements.OfType<MakeViewSql>().Any())
        {
            Line(script, ViewServerCheck.Guard + ";");
        }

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

        if (externals.Count > 0)
        {
            Line(script, PostgreSqlExternalQuestion.Refusal(migration, externals) + ";");
        }

        if (migration.FirstQuestion is { } first)
        {
            Line(script, first.Terminated);
        }

        for (var i = 0; i < migration.Statements.Count; i++)
        {
            Unmade(script, migration, i);

            var statement = migration.Statements[i];
            Line(script, statement.Terminated);

            // As apply does at the end of a sql block, before the next change, whose literals or guard the block may
            // have altered.
            if (statement.EndsSqlBlock)
            {
                Line(script, SetStringsAsStandard);

                if (migration.TouchesRows)
                {
                    Line(
                        script,
                        migration.RunsInTransaction ? SetLocalRowSecurityOff : SetRowSecurityOff
                    );
                }
            }
        }

        Unmade(script, migration, migration.Statements.Count);

        if (migration.RunsInTransaction)
        {
            Line(script, "COMMIT;");

            return;
        }

        // The record is written by who runs the script, whatever the migration set in the session.
        Reset(script);

        if (migration.LastQuestion is not { } question)
        {
            Line(script, record);

            return;
        }

        // Together, so that a tool that goes on after an error does not record it either.
        Line(script, "BEGIN;");
        Line(script, question.Terminated);
        Line(script, record);
        Line(script, "COMMIT;");
    }

    // Where the migration says it, so that a later change of the table finds the policy as after a run.
    private static void Unmade(StringBuilder script, PreparedMigration migration, int position)
    {
        foreach (var policy in migration.Unmade.Where(x => x.Position == position))
        {
            Comment(script, policy.Reason + ".");

            Comment(
                script,
                "If the table does not have it, take these statements out of their comments:"
            );

            foreach (var statement in policy.Statements)
            {
                Comment(script, statement.Terminated);
            }

            Comment(
                script,
                "PostgreSQL joins permissive policies with OR: another one that the table has widens this one, so"
            );

            Comment(script, "drop it too, or make it restrictive.");
        }
    }

    // PostgreSQL ends a comment at a line feed and at a carriage return, and a name may hold either.
    private static void Comment(StringBuilder script, string text) =>
        Line(script, "-- " + LineEnd.Replace(text, "$0-- "));

    private static void Reset(StringBuilder script)
    {
        foreach (var statement in PostgreSqlSessionReset.Statements)
        {
            Line(script, statement + ";");
        }

        Line(script, SetStringsAsStandard);
    }

    private static string LockGuard() =>
        PostgreSqlText.Block(
            $"BEGIN IF NOT {PostgreSqlRunLock.IsHeldHere} "
                + $"THEN RAISE EXCEPTION 'the lock of the database is not held ({PostgreSqlRunLock.Pooler} "
                + "between loses it too)'; END IF; END"
        ) + ";";

    private static string OwnGuard(PostgreSqlHistoryTable history, string name) =>
        PostgreSqlText.Block(
            $"BEGIN IF EXISTS (SELECT 1 FROM {history.Qualified} WHERE \"name\" = '{name}') "
                + $"THEN RAISE EXCEPTION '{name} is applied already'; END IF; END"
        ) + ";";

    // The name is of the letters of a migration, so it stands in a literal and in a message as it is.
    private static string Guard(PostgreSqlHistoryTable history, string previous) =>
        PostgreSqlText.Block(
            $"BEGIN IF NOT EXISTS (SELECT 1 FROM {history.Qualified} WHERE \"name\" = '{previous}') "
                + $"THEN RAISE EXCEPTION '{previous} has to be applied first'; END IF; END"
        ) + ";";

    // The line ends of a script are those of a migration file, whatever the system that writes it.
    private static void Line(StringBuilder script, string text) => script.Append(text).Append('\n');
}
