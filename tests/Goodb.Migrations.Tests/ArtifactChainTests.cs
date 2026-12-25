using System.IO;
using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Migration artifact hashing/determinism + chain integrity (tamper, parent-link).</summary>
public sealed class ArtifactChainTests
{
    private const string EarlierArtifact = """
        {
          "SchemaVersion": 1,
          "Id": "0001",
          "Name": "init",
          "ParentHash": "sha256:0000000000000000000000000000000000000000000000000000000000000000",
          "ContentHash": "sha256:d53e36429a62f72c152bb16e3292ecaa9b1e94baa85222b671406b47c7715364",
          "IsDestructive": false,
          "Operations": [
            {
              "op": "createSchema",
              "Schema": "todo",
              "IsDestructive": false
            },
            {
              "op": "createTable",
              "Table": {
                "Schema": "todo",
                "Name": "todo",
                "Columns": [
                  {
                    "Name": "id",
                    "DslType": "Uuid",
                    "NotNull": true,
                    "PrimaryKey": true,
                    "Default": null
                  },
                  {
                    "Name": "title",
                    "DslType": "String",
                    "NotNull": true,
                    "PrimaryKey": false,
                    "Default": null
                  },
                  {
                    "Name": "done",
                    "DslType": "Bool",
                    "NotNull": true,
                    "PrimaryKey": false,
                    "Default": null
                  }
                ],
                "Constraints": []
              },
              "IsDestructive": false
            },
            {
              "op": "createTable",
              "Table": {
                "Schema": "todo",
                "Name": "todo_list",
                "Columns": [
                  {
                    "Name": "id",
                    "DslType": "Uuid",
                    "NotNull": true,
                    "PrimaryKey": true,
                    "Default": null
                  },
                  {
                    "Name": "name",
                    "DslType": "String",
                    "NotNull": true,
                    "PrimaryKey": false,
                    "Default": null
                  }
                ],
                "Constraints": [
                  {
                    "Kind": "Unique",
                    "Name": "todo_list_name_key",
                    "Columns": [
                      "name"
                    ],
                    "CheckSql": null
                  }
                ]
              },
              "IsDestructive": false
            }
          ],
          "PostSnapshot": {
            "SchemaVersion": 1,
            "Schemas": [
              "todo"
            ],
            "Tables": [
              {
                "Schema": "todo",
                "Name": "todo",
                "Columns": [
                  {
                    "Name": "id",
                    "DslType": "Uuid",
                    "NotNull": true,
                    "PrimaryKey": true,
                    "Default": null
                  },
                  {
                    "Name": "title",
                    "DslType": "String",
                    "NotNull": true,
                    "PrimaryKey": false,
                    "Default": null
                  },
                  {
                    "Name": "done",
                    "DslType": "Bool",
                    "NotNull": true,
                    "PrimaryKey": false,
                    "Default": null
                  }
                ],
                "Constraints": []
              },
              {
                "Schema": "todo",
                "Name": "todo_list",
                "Columns": [
                  {
                    "Name": "id",
                    "DslType": "Uuid",
                    "NotNull": true,
                    "PrimaryKey": true,
                    "Default": null
                  },
                  {
                    "Name": "name",
                    "DslType": "String",
                    "NotNull": true,
                    "PrimaryKey": false,
                    "Default": null
                  }
                ],
                "Constraints": [
                  {
                    "Kind": "Unique",
                    "Name": "todo_list_name_key",
                    "Columns": [
                      "name"
                    ],
                    "CheckSql": null
                  }
                ]
              }
            ]
          }
        }
        """;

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

    // Written before snapshots had foreign keys (024): adding to the format must not read as an edit.
    [Test]
    public async Task A_migration_written_by_an_earlier_version_keeps_its_hash()
    {
        var dir = Path.Combine(Path.GetTempPath(), "goodb_mig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "0001_init.json"), EarlierArtifact);

            var chain = MigrationChain.Load(dir);

            await Assert.That(chain.Validate()).IsEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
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
            "goodb_mig_" + System.Guid.NewGuid().ToString("N")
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
