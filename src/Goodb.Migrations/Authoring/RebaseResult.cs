using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Authoring;

/// <summary>A migration that took another number, as <c>0005_add_email</c> and <c>0006_add_email</c>.</summary>
internal readonly record struct RenumberedMigration(string From, string To);

/// <summary>What became of a <c>migration rebase</c>.</summary>
/// <param name="Diagnostics">What there is to tell: with an error among them, nothing was written.</param>
/// <param name="Renumbered">The files that take another number, in the order of their new ones.</param>
/// <param name="Replayed">How many migrations replay in the new order; 0 when nothing was replayed to the end.</param>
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
    public bool IsRefused => Refusal is not null || Diagnostics.Any(x => x.IsError);

    /// <summary>Whether there was nothing to do.</summary>
    public bool IsUnchanged => !IsRefused && Renumbered.Count == 0 && !IsLockWritten;

    public static RebaseResult Refused(
        string? refusal,
        params IReadOnlyList<DiagnosticInfo> diagnostics
    ) => new(diagnostics, [], 0, IsLockWritten: false, refusal);
}
