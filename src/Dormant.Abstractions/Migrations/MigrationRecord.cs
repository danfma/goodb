namespace Dormant.Abstractions.Migrations;

/// <summary>A migration's identity and applied/pending bookkeeping record (spec FR-020/FR-021; 014).</summary>
/// <param name="Id">The ordered migration id (sequential ordinal, e.g. <c>0001</c>).</param>
/// <param name="Name">The human-readable migration name.</param>
/// <param name="Hash">The applied migration's content hash (tamper/divergence detection; 014).</param>
/// <param name="AppliedAt">When the migration was applied (set by the history store), or null if pending.</param>
public sealed record MigrationRecord(
    string Id,
    string Name,
    string Hash = "",
    System.DateTime? AppliedAt = null
);
