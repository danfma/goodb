using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>How a database came to record a migration.</summary>
internal enum RecordedBy
{
    Apply,
    Script,
    Baseline,
    Marked,
}

/// <summary>One row of <c>migration_history</c> (031).</summary>
/// <param name="Name">The name of the migration, without its number.</param>
/// <param name="Hash">The hash of its file.</param>
/// <param name="Position">The order in which this database got it.</param>
/// <param name="AppliedAt">When.</param>
/// <param name="ToolVersion">Which version of the tool recorded it.</param>
/// <param name="How">By which command.</param>
/// <param name="Sql">The SQL that ran, as sent; empty when nothing ran.</param>
internal sealed record HistoryRecord(
    MigrationName Name,
    MigrationHash Hash,
    int Position,
    DateTime AppliedAt,
    string ToolVersion,
    RecordedBy How,
    string Sql
)
{
    /// <summary>Whether it was recorded without running, so that there is no SQL of it.</summary>
    public bool IsWithoutSql => How is RecordedBy.Baseline or RecordedBy.Marked;
}

/// <summary>What the history of a database gave.</summary>
/// <param name="IsThere">Whether the table exists.</param>
/// <param name="Records">Its rows, in the order the database got them.</param>
/// <param name="Refusal"><c>ORM246</c>, or null.</param>
internal sealed record HistoryReading(
    bool IsThere,
    IReadOnlyList<HistoryRecord> Records,
    MigrationRefusal? Refusal
);
