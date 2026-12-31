using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying;

/// <summary>What runs on a database with a given history.</summary>
/// <param name="Migrations">Those it does not have, in the order they run.</param>
/// <param name="Refusal">Why none of them may run (<c>ORM242</c>), or null.</param>
/// <param name="Warnings">What is said before they run.</param>
internal sealed record PendingMigrations(
    IReadOnlyList<PreparedMigration> Migrations,
    MigrationRefusal? Refusal,
    IReadOnlyList<string> Warnings
);

/// <summary>Migrations that say what a database still lacks.</summary>
internal interface IMigrationSource
{
    /// <summary>Every migration, in the order of the files.</summary>
    MigrationSequence Sequence { get; }

    /// <param name="records">
    /// The history, in the order the database got it, each row agreeing with its migration.
    /// </param>
    PendingMigrations PendingAfter(IReadOnlyList<HistoryRecord> records);

    /// <summary>
    /// The tables of the external entities (049), which the database has to have before these migrations run. One that
    /// the migrations themselves make, and declare external afterwards, is not among them.
    /// </summary>
    /// <param name="pending">The migrations that are about to run.</param>
    IReadOnlyList<PhysicalTable> ExternalTablesBefore(IReadOnlyList<PreparedMigration> pending);

    /// <summary>
    /// The tables of the project once these migrations have run, kept ones and those of external entities aside.
    /// </summary>
    /// <param name="applied">The migrations of the database, in the order it got them.</param>
    IReadOnlyList<PhysicalTable> TablesAfter(IReadOnlyList<MigrationName> applied);

    /// <summary>The views once these migrations have run (099), each after those that it reads.</summary>
    /// <param name="applied">The migrations of the database, in the order it got them.</param>
    IReadOnlyList<ResolvedView> ViewsAfter(IReadOnlyList<MigrationName> applied);

    /// <summary>The columns that are kept then, each with its entity as <c>module.Entity</c>.</summary>
    /// <param name="applied">The migrations of the database, in the order it got them.</param>
    IReadOnlySet<(string Entity, string Column)> KeptColumnsAfter(
        IReadOnlyList<MigrationName> applied
    );
}
