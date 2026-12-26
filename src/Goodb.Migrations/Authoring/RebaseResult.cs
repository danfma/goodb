using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring;

/// <summary>A migration that takes another number.</summary>
internal readonly record struct RenumberedMigration(MigrationFileName From, MigrationFileName To);

/// <summary>What became of a <c>migration rebase</c>.</summary>
/// <param name="Diagnostics">What there is to tell: with an error among them, nothing was written.</param>
/// <param name="Renumbered">The files that take another number, in the order of their new ones.</param>
/// <param name="Replayed">How many migrations replay in the new order; 0 when the rebase was refused.</param>
/// <param name="IsLockWritten">Whether the lock takes another text.</param>
/// <param name="Refusal">Why nothing was changed, where the diagnostics alone do not say it; else null.</param>
internal sealed record RebaseResult(
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    IReadOnlyList<RenumberedMigration> Renumbered,
    int Replayed,
    bool IsLockWritten,
    string? Refusal = null
)
{
    /// <summary>The names whose lines leave the lock, as no file has them and the other lock does not list them.</summary>
    public IReadOnlyList<MigrationName> Dropped { get; init; } = [];

    /// <summary>
    /// What the system said when a write failed after others were made, or null. <see cref="Renumbered"/> then holds
    /// the files that have their new numbers, and the same rebase asked again makes the rest.
    /// </summary>
    public string? Interruption { get; init; }

    public bool IsRefused =>
        Refusal is not null || Interruption is not null || Diagnostics.Any(x => x.IsError);

    /// <summary>Whether there was nothing to do.</summary>
    public bool IsUnchanged => !IsRefused && Renumbered.Count == 0 && !IsLockWritten;

    public static RebaseResult Refused(
        string? refusal,
        params IReadOnlyList<DiagnosticInfo> diagnostics
    ) => new(diagnostics, [], 0, IsLockWritten: false, refusal);
}
