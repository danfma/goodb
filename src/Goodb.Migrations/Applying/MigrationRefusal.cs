using System.Data.Common;
using System.Globalization;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>Why a migration was not applied, or a script not written.</summary>
/// <param name="Code">The number of the diagnostic.</param>
/// <param name="Message">What it says.</param>
internal sealed record MigrationRefusal(string Code, string Message)
{
    private const string AfterAnEdit = "After an edit of the file, run 'goodb migration lock'.\n";

    /// <summary>The statement that failed, when one did.</summary>
    public ChangeSql? Statement { get; init; }

    /// <summary>
    /// The texts in <see cref="Message"/> that are not of Goodb, as statements and queries, each exactly as it stands
    /// there. Who shows the message leaves them as they are.
    /// </summary>
    public IReadOnlyList<string> Cited { get; init; } = [];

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

    /// <summary>A migration that adopts an index which the database does not have, and so did not begin.</summary>
    public static MigrationRefusal Unadopted(
        PreparedMigration migration,
        IReadOnlyList<UnadoptedIndex> unadopted,
        IReadOnlyList<string> applied
    ) =>
        Of(
            DiagnosticDescriptors.AdoptedIndexDiffers,
            migration.File.Label,
            $"the database does not have what it adopts:\n  {string.Join("\n  ", unadopted.Select(x => x.Said))}\n"
                + OtherIndex([.. unadopted.Where(x => !x.IsOfCondition)])
                + OtherCondition([.. unadopted.Where(x => x.IsOfCondition)])
                + AfterAnEdit
                + $"Nothing of it ran. {Before(applied)}"
        ) with
        {
            Cited = [.. unadopted.SelectMany(x => x.Cited)],
        };

    /// <summary>A migration that adopts a column which the database does not compute so (116), and so did not begin.</summary>
    public static MigrationRefusal UnadoptedColumns(
        PreparedMigration migration,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> applied
    ) =>
        Of(
            DiagnosticDescriptors.AdoptedIndexDiffers,
            migration.File.Label,
            $"the database does not have what it adopts:\n  {string.Join("\n  ", columns)}\n"
                + "Write what the database computes, or drop that column in a 'sql' block and write 'add', which makes "
                + $"it.\n{AfterAnEdit}Nothing of it ran. {Before(applied)}"
        );

    /// <summary>A migration that adopts a view which the database has otherwise (099), and so did not begin.</summary>
    public static MigrationRefusal Unadopted(
        PreparedMigration migration,
        IReadOnlyList<string> views,
        IReadOnlyList<string> applied
    ) =>
        Of(
            DiagnosticDescriptors.ViewDiffers,
            $"{migration.File.Label} was not applied: {string.Join('\n', views)}\nNothing of it ran. {Before(applied)}"
        );

    /// <summary>
    /// A migration that declares external what the database has otherwise, though those before it ran, and so did not begin.
    /// </summary>
    public static MigrationRefusal WithoutItsExternals(
        PreparedMigration migration,
        string lacking,
        IReadOnlyList<string> applied
    ) =>
        Of(
            DiagnosticDescriptors.ExternalTableDiffers,
            $"{migration.File.Label} was not applied: {lacking}\nNothing of it ran. {Before(applied)}"
        );

    /// <summary>A migration that was rolled back for what the database holds.</summary>
    public static MigrationRefusal Refused(
        PreparedMigration migration,
        ChangeSql? statement,
        StatementRefusedException refused,
        IReadOnlyList<string> applied
    )
    {
        var at = statement is null ? string.Empty : $"\nAt {statement.Source}.";

        return Of(
            refused.Diagnostic,
            migration.File.Label,
            $"{refused.Message}{at}\n{Before(applied)}"
        ) with
        {
            Statement = statement,
            Cited = refused.Cited,
        };
    }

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
            Cited = migration.RunsInTransaction ? [] : CitedOf(unanswered.Ran),
        };
    }

    /// <summary>A file without a transaction, one of whose statements gave up the lock of the database.</summary>
    public static MigrationRefusal GaveUpTheLock(
        PreparedMigration migration,
        string otherCausesOfLoss,
        IReadOnlyList<ChangeSql> ran,
        IReadOnlyList<string> applied
    ) =>
        NotApplied(
            migration,
            "The lock of the database is gone after a statement of it, and it cannot go on without it. If the statement "
                + "gave it up, take that out of the file, which may be edited while it is not applied. The next apply "
                + "runs the file from the top, "
                + $"so what stays in it has to bear running twice. {Stayed(ran)}\n{otherCausesOfLoss}",
            applied
        ) with
        {
            Ran = ran,
            Cited = CitedOf(ran),
        };

    /// <summary>A migration that the database failed, with what a person needs to mend it.</summary>
    /// <param name="migration">The migration.</param>
    /// <param name="statement">The statement that failed; null when the failure is of none of the migration's.</param>
    /// <param name="failure">What the database says.</param>
    /// <param name="statements">The database that it ran on.</param>
    /// <param name="ran">The statements that ran and stay.</param>
    /// <param name="applied">The migrations that were applied before it, in this run.</param>
    public static MigrationRefusal Failed(
        PreparedMigration migration,
        ChangeSql? statement,
        DbException failure,
        IStatementExecution statements,
        IReadOnlyList<ChangeSql> ran,
        IReadOnlyList<string> applied
    )
    {
        var refusing =
            statement?.Refusal is { } rows && failure.SqlState == rows.SqlState ? rows : null;

        if (statement is not null && statements.RefusalOf(statement, failure) is { } own)
        {
            var stayed = migration.RunsInTransaction ? string.Empty : Stayed(ran) + "\n";

            return own with
            {
                Message =
                    $"{migration.File.Label} was not applied: {own.Message}\n{stayed}{Before(applied)}",
                Statement = statement,
                Ran = migration.RunsInTransaction ? [] : ran,
                Cited = migration.RunsInTransaction ? own.Cited : CitedOf(ran),
            };
        }

        var parts = new List<string>();
        var cited = new List<string>();

        if (refusing is not null)
        {
            parts.Add($"{refusing.Problem} {refusing.Query}");
            cited.Add(refusing.Query);
        }

        parts.Add(
            (statement is null ? "It failed" : $"{statement.Source} failed")
                + $" with {failure.SqlState ?? "no SQLSTATE"}: {Said(failure)}"
        );

        if (statement is not null && !RefusesByItself(statement, failure))
        {
            parts.Add("SQL: " + statement.Sql);
            cited.Add(statement.Sql);
        }

        if (statement is CreateIndexSql && statements.IsNameTaken(failure))
        {
            parts.Add(
                "Note: if the database has this already, say it with 'adopt' in place of 'add', in an "
                    + "'alter entity': it checks that it is that one, and runs nothing."
            );
        }

        var missingValue = statement is null ? null : statements.MissingValueNote(statement);

        if (missingValue is not null)
        {
            parts.Add(missingValue);
        }

        var failureNote = statement is null ? null : statements.FailureNote(statement, failure);

        if (failureNote is not null)
        {
            parts.Add(failureNote);
        }

        if (!migration.RunsInTransaction)
        {
            if (statement is not null && missingValue is null && statements.IsUnanswered(failure))
            {
                parts.Add("Whether it took effect is not known: the server did not say.");
            }

            parts.Add(Stayed(ran));
            cited.AddRange(CitedOf(ran));
        }

        parts.Add(Before(applied));

        var diagnostic = refusing is null
            ? DiagnosticDescriptors.FailedMigrationStatement
            : DiagnosticDescriptors.ExistingRowsRefuse;

        return Of(diagnostic, migration.File.Label, string.Join('\n', parts)) with
        {
            Statement = statement,
            Ran = migration.RunsInTransaction ? [] : ran,
            Cited = cited,
        };
    }

    private static bool RefusesByItself(ChangeSql statement, DbException failure) =>
        statement.RefusesWith is { } state && failure.SqlState == state;

    // Npgsql starts its message with the SQLSTATE, which is said already.
    private static string Said(DbException failure) =>
        failure.SqlState is { } state
        && failure.Message.StartsWith(state + ": ", StringComparison.Ordinal)
            ? failure.Message[(state.Length + 2)..]
            : failure.Message;

    /// <summary>What <see cref="RanAndStay"/> cites of these statements.</summary>
    public static IReadOnlyList<string> CitedOf(IReadOnlyList<ChangeSql> ran) =>
        [.. ran.Select(x => x.Terminated)];

    private static string Stayed(IReadOnlyList<ChangeSql> ran) =>
        ran.Count == 0 ? "No statement of the file is known to have run." : RanAndStay(ran);

    /// <summary>What is said of the statements of a file without a transaction that ran.</summary>
    public static string RanAndStay(IReadOnlyList<ChangeSql> ran) =>
        "These statements of the file ran and stay: "
        + string.Join(' ', ran.Select(x => x.Terminated));

    private static string OtherIndex(IReadOnlyList<UnadoptedIndex> unadopted) =>
        unadopted.Count == 0
            ? string.Empty
            : $"Write the {KindsOf(unadopted)} as the database has it, or 'add' in place of 'adopt' to have it made.\n";

    // Its name is taken, so 'add' would not make it, and what the database says of a condition is SQL.
    private static string OtherCondition(IReadOnlyList<UnadoptedIndex> unadopted) =>
        unadopted.Count == 0
            ? string.Empty
            : $"For a condition: make the {KindsOf(unadopted)} of the database again as the migration says it, or write "
                + "it as SQL (where: \"...\", language: \"sql\") in the schema and in the 'adopt'.\n";

    private static string KindsOf(IReadOnlyList<UnadoptedIndex> unadopted) =>
        string.Join(" or the ", unadopted.Select(x => x.Kind).Distinct());

    private static string Before(IReadOnlyList<string> applied) =>
        applied.Count == 0
            ? "Nothing was applied before it."
            : $"Applied before it: {string.Join(", ", applied)}.";
}
