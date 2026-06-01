using System;
using System.Collections.Generic;

namespace Dormant.Migrations;

/// <summary>
/// The ordered, hash-chained sequence of migration artifacts loaded from a migrations directory
/// (Feature 014). The head is the highest-ordinal migration; each migration's <c>ParentHash</c> must
/// equal the previous migration's <c>ContentHash</c> (a git-style linear chain). A broken link or a
/// recomputed-hash mismatch signals corruption/tampering.
/// </summary>
public sealed class MigrationChain
{
    /// <summary>Loads and orders the chain from a directory.</summary>
    public static MigrationChain Load(string migrationsDir) =>
        new(MigrationArtifactStore.LoadAll(migrationsDir));

    /// <summary>Constructs a chain from already-ordered migrations.</summary>
    public MigrationChain(IReadOnlyList<Migration> migrations) => Migrations = migrations;

    /// <summary>The migrations in chain order.</summary>
    public IReadOnlyList<Migration> Migrations { get; }

    /// <summary>The latest migration, or <see langword="null"/> for an empty chain.</summary>
    public Migration? Head => Migrations.Count == 0 ? null : Migrations[^1];

    /// <summary>The head's content hash, or the root sentinel for an empty chain (the next fork point).</summary>
    public string HeadHash => Head?.ContentHash ?? Migration.RootParentHash;

    /// <summary>
    /// Validates chain integrity: contiguous parent links from the root and untampered content hashes.
    /// Returns a human-readable problem for each break, or an empty list when the chain is sound.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        var expectedParent = Migration.RootParentHash;
        foreach (var m in Migrations)
        {
            if (!m.HashMatches())
            {
                problems.Add(
                    $"Migration {m.Id} '{m.Name}' was edited after creation (content hash mismatch)."
                );
            }

            if (!string.Equals(m.ParentHash, expectedParent, StringComparison.Ordinal))
            {
                problems.Add(
                    $"Migration {m.Id} '{m.Name}' does not chain onto its predecessor (parent hash mismatch)."
                );
            }

            expectedParent = m.ContentHash;
        }

        return problems;
    }
}
