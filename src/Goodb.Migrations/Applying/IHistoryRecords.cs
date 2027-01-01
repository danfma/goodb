using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The history that a database keeps of its migrations. Reading it takes no lock and creates nothing; who writes to it
/// holds the lock of the database, and gives the session and the transaction.
/// </summary>
internal interface IHistoryRecords
{
    ValueTask<HistoryReading> ReadAsync(IDbSession session, CancellationToken cancellationToken);

    ValueTask CreateIfMissingAsync(IDbSession session, CancellationToken cancellationToken);

    /// <summary>Records a migration after those that are there.</summary>
    ValueTask RecordAsync(
        IDbSession session,
        PreparedMigration migration,
        RecordedBy how,
        string toolVersion,
        CancellationToken cancellationToken
    );

    /// <summary>Writes into the record of a migration the SQL that ran, where it is not what was recorded.</summary>
    ValueTask RewriteSqlAsync(
        IDbSession session,
        string name,
        string sql,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Writes into the record of a migration another hash of its file, with the SQL of it where that is given, and nothing
    /// else; false when no record was written, as where a trigger keeps it.
    /// </summary>
    ValueTask<bool> RewriteRecordAsync(
        IDbSession session,
        string name,
        MigrationHash hash,
        string? sql,
        CancellationToken cancellationToken
    );

    /// <summary>Removes the record of a migration; false when there is none.</summary>
    ValueTask<bool> ForgetAsync(
        IDbSession session,
        string name,
        CancellationToken cancellationToken
    );
}
