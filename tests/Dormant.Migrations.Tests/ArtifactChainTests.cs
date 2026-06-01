using System.IO;
using Dormant.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.Migrations.Tests;

/// <summary>Migration artifact hashing/determinism + chain integrity (tamper, parent-link).</summary>
public sealed class ArtifactChainTests
{
    [Test]
    public async Task Same_change_yields_identical_content_hash()
    {
        var diffA = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV2());
        var diffB = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV2());
        var a = Migration.Create(
            "0001",
            "evolve",
            Migration.RootParentHash,
            diffA,
            Fixtures.TodoV2()
        );
        var b = Migration.Create(
            "0001",
            "evolve",
            Migration.RootParentHash,
            diffB,
            Fixtures.TodoV2()
        );
        await Assert.That(a.ContentHash).IsEqualTo(b.ContentHash); // deterministic (SC-007)
        await Assert.That(a.HashMatches()).IsTrue();
    }

    [Test]
    public async Task Tampered_migration_fails_hash_check()
    {
        var diff = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV2());
        var m = Migration.Create(
            "0001",
            "evolve",
            Migration.RootParentHash,
            diff,
            Fixtures.TodoV2()
        );
        var tampered = m with { Name = "renamed-after-the-fact" }; // edit without recomputing hash
        await Assert.That(tampered.HashMatches()).IsFalse();
    }

    [Test]
    public async Task Roundtrip_through_disk_preserves_hash()
    {
        var dir = Path.Combine(
            Path.GetTempPath(),
            "dormant_mig_" + System.Guid.NewGuid().ToString("N")
        );
        try
        {
            var diff = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV2());
            var m = Migration.Create(
                "0001",
                "evolve",
                Migration.RootParentHash,
                diff,
                Fixtures.TodoV2()
            );
            MigrationArtifactStore.Write(dir, m);

            var loaded = MigrationArtifactStore.LoadAll(dir);
            await Assert.That(loaded.Count).IsEqualTo(1);
            await Assert.That(loaded[0].ContentHash).IsEqualTo(m.ContentHash);
            await Assert.That(loaded[0].HashMatches()).IsTrue();
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Test]
    public async Task Chain_validates_contiguous_links_and_detects_breaks()
    {
        var d1 = SchemaDiffer.Diff(SchemaSnapshotRegistry.Empty, Fixtures.TodoV1());
        var m1 = Migration.Create("0001", "init", Migration.RootParentHash, d1, Fixtures.TodoV1());
        var d2 = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV2());
        var m2 = Migration.Create("0002", "evolve", m1.ContentHash, d2, Fixtures.TodoV2());

        await Assert.That(new MigrationChain(new[] { m1, m2 }).Validate().Count).IsEqualTo(0);

        // A second migration that forked from the root (not from m1) breaks the chain.
        var orphan = Migration.Create(
            "0002",
            "evolve",
            Migration.RootParentHash,
            d2,
            Fixtures.TodoV2()
        );
        await Assert
            .That(new MigrationChain(new[] { m1, orphan }).Validate().Count)
            .IsGreaterThan(0);
    }
}
