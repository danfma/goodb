using System.Data.Common;
using System.Globalization;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Applying;

/// <summary>Why a migration was not applied, or a script not written.</summary>
/// <param name="Code">The number of the diagnostic.</param>
/// <param name="Message">What it says.</param>
internal sealed record MigrationRefusal(string Code, string Message)
{
    /// <summary>The statement that failed, when one did.</summary>
    public ChangeSql? Statement { get; init; }

    /// <summary>The statements that ran and stay, of a migration without a transaction.</summary>
    public IReadOnlyList<ChangeSql> Ran { get; init; } = [];

    public static MigrationRefusal Of(DiagnosticDescriptor diagnostic, params object[] arguments) =>
        new(
            diagnostic.Id,
            string.Format(CultureInfo.InvariantCulture, diagnostic.MessageFormat, arguments)
        );

    public static MigrationRefusal Destructive(PreparedMigration migration) =>
        Of(
            DiagnosticDescriptors.DestructiveMigration,
            migration.File.Label,
            string.Join(", ", migration.Drops)
        );

    /// <summary>A migration that has tables in the schema of the history, or null.</summary>
    public static MigrationRefusal? InTheSchemaOfTheHistory(
        IEnumerable<PreparedMigration> migrations,
        HistorySchema history
    )
    {
        foreach (var migration in migrations)
        {
            foreach (var (schema, source) in migration.Schemas)
            {
                if (schema == history.Name)
                {
                    return Of(
                        DiagnosticDescriptors.StatementDoesNotFit,
                        $"{source}: {migration.File.Label} names the database schema '{schema}', which holds the "
                            + "history of migrations. Give the history another schema, or take that name out of the migration if "
                            + "it was never applied."
                    );
                }
            }
        }

        return null;
    }

    /// <summary>A migration that did not begin, or did not end, for a reason that is of the run.</summary>
    public static MigrationRefusal NotApplied(
        PreparedMigration migration,
        string reason,
        IReadOnlyList<string> applied
    ) =>
        Of(
            DiagnosticDescriptors.FailedMigrationStatement,
            migration.File.Label,
            $"{reason}\n{Before(applied)}"
        );

    /// <summary>
    /// A migration whose commit, or whose record without a transaction, was not answered, though its record is there.
    /// </summary>
    public static MigrationRefusal AppliedUnanswered(
        PreparedMigration migration,
        DbException failure
    ) =>
        new(
            DiagnosticDescriptors.FailedMigrationStatement.Id,
            $"{migration.File.Label} is applied: the answer that said so was lost ({Said(failure)}), and its record "
                + "is there. Run apply again for the migrations after it."
        );

    /// <summary>A migration of which nobody can say whether it was applied.</summary>
    public static MigrationRefusal NotKnown(
        PreparedMigration migration,
        Unanswered unanswered,
        bool wasRead,
        IReadOnlyList<string> applied
    )
    {
        var said = Said(unanswered.Failure);

        var found = wasRead
            ? "the record is not there, though the server may still be writing it"
            : "the history could not be read to look for its record";

        var reason = migration.RunsInTransaction
            ? $"It is not known whether {migration.File.Label} was applied: the answer of its commit was lost "
                + $"({said}) and {found}."
            : $"It is not known whether {migration.File.Label} is recorded: the answer of its record was lost "
                + $"({said}) and {found}.\n"
                + Stayed(unanswered.Ran);

        return new MigrationRefusal(
            DiagnosticDescriptors.FailedMigrationStatement.Id,
            $"{reason} Look at the history before running apply again.\n{Before(applied)}"
        )
        {
            Ran = unanswered.Ran,
        };
    }

    /// <summary>A file without a transaction, one of whose statements gave up the lock of the database.</summary>
    public static MigrationRefusal GaveUpTheLock(
        PreparedMigration migration,
        IReadOnlyList<ChangeSql> ran,
        IReadOnlyList<string> applied
    ) =>
        NotApplied(
            migration,
            "A statement of it gave up the lock of the database, without which it cannot go on. Take that out of "
                + "the file, which may be edited while it is not applied. The next apply runs the file from the top, "
                + $"so what stays in it has to bear running twice. {Stayed(ran)}",
            applied
        ) with
        {
            Ran = ran,
        };

    /// <summary>A migration that the database failed, with what a person needs to mend it.</summary>
    /// <param name="migration">The migration.</param>
    /// <param name="statement">The statement that failed; null when the failure is of none of the migration's.</param>
    /// <param name="failure">What the database says.</param>
    /// <param name="ran">The statements that ran and stay.</param>
    /// <param name="applied">The migrations that were applied before it, in this run.</param>
    public static MigrationRefusal Failed(
        PreparedMigration migration,
        ChangeSql? statement,
        DbException failure,
        IReadOnlyList<ChangeSql> ran,
        IReadOnlyList<string> applied
    )
    {
        var refusing =
            statement?.Refusal is { } rows && rows.SqlState == failure.SqlState ? rows : null;

        var parts = new List<string>();

        if (refusing is not null)
        {
            parts.Add($"{refusing.Problem} {refusing.Query}");
        }

        parts.Add(
            (statement is null ? "It failed" : $"{statement.Source} failed")
                + $" with {failure.SqlState ?? "no SQLSTATE"}: {Said(failure)}"
        );

        if (statement is not null)
        {
            parts.Add("SQL: " + statement.Sql);
        }

        // The server refuses a '$1' that is given no value with 08P01, which does not name it, and which of a
        // connection says that nobody knows.
        var asksForAValue =
            statement is { IsAsWritten: true }
            && SqlBlockScanner.RefersToACallerParameter(statement.Sql);

        if (asksForAValue)
        {
            parts.Add("Note: a sql block is given no value for '$1', or for any such number.");
        }

        if (!migration.RunsInTransaction)
        {
            if (statement is not null && !asksForAValue && MigrationRun.IsUnanswered(failure))
            {
                parts.Add("Whether it took effect is not known: the server did not say.");
            }

            parts.Add(Stayed(ran));
        }

        parts.Add(Before(applied));

        var diagnostic = refusing is null
            ? DiagnosticDescriptors.FailedMigrationStatement
            : DiagnosticDescriptors.ExistingRowsRefuse;

        return Of(diagnostic, migration.File.Label, string.Join('\n', parts)) with
        {
            Statement = statement,
            Ran = migration.RunsInTransaction ? [] : ran,
        };
    }

    // Npgsql starts its message with the SQLSTATE, which is said already.
    private static string Said(DbException failure) =>
        failure.SqlState is { } state
        && failure.Message.StartsWith(state + ": ", StringComparison.Ordinal)
            ? failure.Message[(state.Length + 2)..]
            : failure.Message;

    private static string Stayed(IReadOnlyList<ChangeSql> ran) =>
        ran.Count == 0
            ? "No statement of the file is known to have run."
            : "These statements of the file ran and stay: "
                + string.Join(' ', ran.Select(x => x.Terminated));

    private static string Before(IReadOnlyList<string> applied) =>
        applied.Count == 0
            ? "Nothing was applied before it."
            : $"Applied before it: {string.Join(", ", applied)}.";
}
