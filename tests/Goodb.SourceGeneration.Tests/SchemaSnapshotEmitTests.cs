using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 014: the generator emits one dialect-neutral schema snapshot, registered at module init, and
/// it is deterministic (byte-identical across runs — SC-007).
/// </summary>
public sealed class SchemaSnapshotEmitTests
{
    private const string Schema = """
        module app;

        entity User {
          id: Uuid @primary;
          email: String @unique;
        }

        entity Post {
          id: Uuid @primary;
          title: String;
          author: User;
        }
        """;

    private static string SnapshotSource(string schema)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", schema)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        var sources = driver.GetRunResult().Results[0].GeneratedSources;
        var snapshot = sources.Single(s => s.HintName == "__GoodbSchemaSnapshot.g.cs");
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

    // Feature 061.
    [Test]
    public async Task A_check_of_one_database_says_it_and_holds_its_text()
    {
        var src = SnapshotSource(
            """
            module app;

            @postgres::check("code ~ 'a'", language: "sql", name: "item_pg")
            @sqlite::check("code GLOB 'a'", language: "sql", name: "item_lite")
            entity Item { id: Int @primary; code: String; }
            """
        );

        await Assert.That(src).Contains("code ~ 'a'");
        await Assert.That(src).Contains("code GLOB 'a'");
        await Assert.That(src).Contains("DialectId.PostgreSql");
        await Assert.That(src).Contains("DialectId.Sqlite");
    }

    // Feature 061: the note reaches the build.
    [Test]
    public async Task A_text_that_looks_like_SQL_is_told_to_say_so_by_the_build()
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText(
                "schema/app.goql",
                "module app; @check(\"length(code) == 1\", name: \"c\") entity E { id: Int @primary; code: String; }"
            )
        );

        var result = driver.RunGenerators(CSharpCompilation.Create("Tests")).GetRunResult();

        await Assert
            .That(
                result
                    .Diagnostics.Single()
                    .GetMessage(System.Globalization.CultureInfo.InvariantCulture)
            )
            .Contains("language: \"sql\"");
    }

    [Test]
    public async Task Snapshot_emission_is_deterministic()
    {
        await Assert.That(SnapshotSource(Schema)).IsEqualTo(SnapshotSource(Schema));
    }
}
