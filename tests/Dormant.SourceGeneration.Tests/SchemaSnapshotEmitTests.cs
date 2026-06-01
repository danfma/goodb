using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.SourceGeneration.Tests;

/// <summary>
/// Feature 014: the generator emits one dialect-neutral schema snapshot, registered at module init, and
/// it is deterministic (byte-identical across runs — SC-007).
/// </summary>
public sealed class SchemaSnapshotEmitTests
{
    private const string Schema = """
        module app;

        entity User {
          id: Uuid { constraint primary; }
          email: String { constraint unique; }
        }

        entity Post {
          id: Uuid { constraint primary; }
          title: String;
          author: User;
        }
        """;

    private static string SnapshotSource(string schema)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.dqls", schema)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        var sources = driver.GetRunResult().Results[0].GeneratedSources;
        var snapshot = sources.Single(s => s.HintName == "__DormantSchemaSnapshot.g.cs");
        return snapshot.SourceText.ToString();
    }

    [Test]
    public async Task Emits_a_registered_snapshot_with_tables_and_fk()
    {
        var src = SnapshotSource(Schema);
        await Assert.That(src).Contains("ModuleInitializer");
        await Assert.That(src).Contains("SchemaSnapshotRegistry.Register");
        await Assert.That(src).Contains("\"user\"");
        await Assert.That(src).Contains("\"post\"");
        await Assert.That(src).Contains("\"author_id\""); // single-ref FK column
        await Assert.That(src).Contains("ConstraintSnapshotKind.Unique");
    }

    [Test]
    public async Task Snapshot_emission_is_deterministic()
    {
        await Assert.That(SnapshotSource(Schema)).IsEqualTo(SnapshotSource(Schema));
    }
}
