using System.Data.Common;
using System.Globalization;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Diagnostics;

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
                + $" with {failure.SqlState ?? "no SQLSTATE"}: {failure.Message}"
        );

        if (statement is not null)
        {
            parts.Add("SQL: " + statement.Sql);
        }

        if (!migration.RunsInTransaction)
        {
            parts.Add(
                ran.Count == 0
                    ? "No statement of the file ran."
                    : "These statements of the file ran and stay: "
                        + string.Join(' ', ran.Select(x => x.Terminated))
            );
        }

        parts.Add(
            applied.Count == 0
                ? "Nothing was applied before it."
                : $"Applied before it: {string.Join(", ", applied)}."
        );

        var diagnostic = refusing is null
            ? DiagnosticDescriptors.FailedMigrationStatement
            : DiagnosticDescriptors.ExistingRowsRefuse;

        return Of(diagnostic, migration.File.Label, string.Join('\n', parts)) with
        {
            Statement = statement,
            Ran = migration.RunsInTransaction ? [] : ran,
        };
    }
}
