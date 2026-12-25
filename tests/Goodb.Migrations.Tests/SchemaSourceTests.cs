using System.IO;
using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>The text of the schema files that a snapshot carries (specs/031).</summary>
public sealed class SchemaSourceTests
{
    private static readonly SchemaSource Planner = new(
        "schema/app.goql",
        "module planner;",
        "snake_case"
    );

    private static readonly SchemaSource Agenda = new(
        "schema/app.goql",
        "module agenda;",
        "verbatim"
    );

    private static readonly SchemaSource Shared = new("a.goql", "module shared;", "snake_case");

    private static readonly string[] Expected =
    [
        "a.goql snake_case",
        "schema/app.goql snake_case",
        "schema/app.goql verbatim",
    ];

    [Test]
    public async Task The_sources_of_the_assemblies_add_up_in_an_order_of_their_own()
    {
        var planner = SchemaSnapshotRegistry.Empty with { Sources = [Planner, Shared] };
        var agenda = SchemaSnapshotRegistry.Empty with { Sources = [Agenda] };

        var oneWay = SchemaSnapshotRegistry.Combine([planner, agenda]);
        var other = SchemaSnapshotRegistry.Combine([agenda, planner]);

        await Assert.That(Said(oneWay)).IsEqualTo(string.Join(",", Expected));
        await Assert.That(Said(other)).IsEqualTo(Said(oneWay));
    }

    // The artifacts that exist keep their content and their hash.
    [Test]
    public async Task The_sources_are_no_part_of_an_artifact()
    {
        var without = Fixtures.TodoV2();
        var with = without with { Sources = [Planner] };
        var diff = SchemaDiffer.Diff(Fixtures.TodoV1(), without);

        var plain = Migration.Create("0001", "evolve", Migration.RootParentHash, diff, without);
        var carrying = Migration.Create("0001", "evolve", Migration.RootParentHash, diff, with);

        await Assert.That(carrying.ContentHash).IsEqualTo(plain.ContentHash);
        await Assert.That(Written(carrying)).IsEqualTo(Written(plain));
    }

    // The content of the file that the store writes for a migration.
    private static string Written(Migration migration)
    {
        var folder = Directory.CreateTempSubdirectory("goodb_sources_");

        try
        {
            MigrationArtifactStore.Write(folder.FullName, migration);

            return File.ReadAllText(folder.GetFiles().Single().FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string Said(SchemaSnapshot snapshot) =>
        string.Join(",", snapshot.Sources.Select(x => $"{x.Path} {x.NamingConvention}"));
}
