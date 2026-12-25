using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>
/// A migration without a transaction that was cancelled: what ran of it stays, and who cancelled has to know what.
/// </summary>
internal sealed class MigrationCanceledException : OperationCanceledException
{
    public MigrationCanceledException(
        PreparedMigration migration,
        IReadOnlyList<ChangeSql> ran,
        ChangeSql? running,
        OperationCanceledException cancellation
    )
        : base(Said(migration, ran, running), cancellation, cancellation.CancellationToken) =>
        Ran = ran;

    /// <summary>The statements that ran and stay.</summary>
    public IReadOnlyList<ChangeSql> Ran { get; }

    private static string Said(
        PreparedMigration migration,
        IReadOnlyList<ChangeSql> ran,
        ChangeSql? running
    )
    {
        var stayed =
            ran.Count == 0
                ? "No statement of the file ran."
                : "These statements of the file ran and stay: "
                    + string.Join(' ', ran.Select(x => x.Terminated));

        var interrupted = running is null
            ? string.Empty
            : $"\nWhether this one took effect is not known: {running.Terminated}";

        return $"{migration.File.Label} was cancelled and is not recorded. {stayed}{interrupted}";
    }
}
