using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dormant.Abstractions.Migrations;

namespace Dormant.Migrations;

/// <summary>The hashed content of a migration (everything except its own content hash).</summary>
/// <param name="SchemaVersion">Artifact format version.</param>
/// <param name="Id">Sequential ordinal id (e.g. <c>0001</c>).</param>
/// <param name="Name">Human-readable name.</param>
/// <param name="ParentHash">The previous migration's content hash, or the root sentinel.</param>
/// <param name="IsDestructive">Whether any operation is destructive.</param>
/// <param name="Operations">The neutral operations.</param>
/// <param name="PostSnapshot">The schema snapshot after this migration (the next diff's "before").</param>
public sealed record MigrationPayload(
    int SchemaVersion,
    string Id,
    string Name,
    string ParentHash,
    bool IsDestructive,
    IReadOnlyList<MigrationOperation> Operations,
    SchemaSnapshot PostSnapshot
);

/// <summary>
/// An on-disk migration artifact: its hashed payload plus the computed content hash (Feature 014).
/// Immutable; editing the file changes the recomputed hash, which breaks the chain link and mismatches
/// the database history (tamper-evident, FR-005 / SC-008).
/// </summary>
public sealed record Migration(
    int SchemaVersion,
    string Id,
    string Name,
    string ParentHash,
    string ContentHash,
    bool IsDestructive,
    IReadOnlyList<MigrationOperation> Operations,
    SchemaSnapshot PostSnapshot
)
{
    /// <summary>The content hash of the very first migration's parent (chain root).</summary>
    public const string RootParentHash =
        "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    private const int CurrentSchemaVersion = 1;

    /// <summary>Builds a migration from a diff, computing its content hash from the payload.</summary>
    public static Migration Create(
        string id,
        string name,
        string parentHash,
        SchemaDiff diff,
        SchemaSnapshot postSnapshot
    )
    {
        var payload = new MigrationPayload(
            CurrentSchemaVersion,
            id,
            name,
            parentHash,
            diff.IsDestructive,
            diff.Operations,
            postSnapshot
        );
        var hash = ComputeHash(payload);
        return new Migration(
            payload.SchemaVersion,
            payload.Id,
            payload.Name,
            payload.ParentHash,
            hash,
            payload.IsDestructive,
            payload.Operations,
            payload.PostSnapshot
        );
    }

    /// <summary>Recomputes this migration's content hash from its payload (for tamper verification).</summary>
    public string RecomputeHash() =>
        ComputeHash(
            new MigrationPayload(
                SchemaVersion,
                Id,
                Name,
                ParentHash,
                IsDestructive,
                Operations,
                PostSnapshot
            )
        );

    /// <summary>Whether the stored content hash matches a fresh recomputation (untampered).</summary>
    public bool HashMatches() =>
        string.Equals(ContentHash, RecomputeHash(), StringComparison.Ordinal);

    private static string ComputeHash(MigrationPayload payload)
    {
        var json = JsonSerializer.Serialize(
            payload,
            MigrationJsonContext.Canonical.MigrationPayload
        );
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        var sb = new StringBuilder("sha256:", 7 + (bytes.Length * 2));
        foreach (var b in bytes)
        {
            sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }
}

/// <summary>Reads/writes migration artifacts as deterministic JSON files under a migrations directory.</summary>
public static class MigrationArtifactStore
{
    /// <summary>The file name for a migration: <c>&lt;id&gt;_&lt;slug&gt;.json</c>.</summary>
    public static string FileName(Migration migration) =>
        $"{migration.Id}_{Slug(migration.Name)}.json";

    /// <summary>Writes a migration artifact (pretty, human-reviewable) to the directory.</summary>
    public static string Write(string migrationsDir, Migration migration)
    {
        Directory.CreateDirectory(migrationsDir);
        var path = Path.Combine(migrationsDir, FileName(migration));
        var json = JsonSerializer.Serialize(migration, MigrationJsonContext.Pretty.Migration);
        File.WriteAllText(path, json);
        return path;
    }

    /// <summary>Loads all migration artifacts from the directory, ordered by id.</summary>
    public static IReadOnlyList<Migration> LoadAll(string migrationsDir)
    {
        if (!Directory.Exists(migrationsDir))
        {
            return Array.Empty<Migration>();
        }

        var migrations = new List<Migration>();
        foreach (var file in Directory.EnumerateFiles(migrationsDir, "*.json"))
        {
            var json = File.ReadAllText(file);
            var migration =
                JsonSerializer.Deserialize(json, MigrationJsonContext.Pretty.Migration)
                ?? throw new InvalidOperationException($"Unreadable migration artifact: {file}");
            migrations.Add(migration);
        }

        // Order by (id length, then ordinal) so a widened id ("10000") sorts after "9999" rather than
        // before it (ordinal-only would place '1' < '9'); ids are zero-padded, so same-width compare numerically.
        return migrations
            .OrderBy(m => m.Id.Length)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Formats the next sequential ordinal id (zero-padded to 4).</summary>
    public static string NextId(int count) =>
        (count + 1).ToString("D4", CultureInfo.InvariantCulture);

    private static string Slug(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        }

        var slug = sb.ToString().Trim('_');
        return slug.Length == 0 ? "migration" : slug;
    }
}
