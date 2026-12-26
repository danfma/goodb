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

    private static string Said(SchemaSnapshot snapshot) =>
        string.Join(",", snapshot.Sources.Select(x => $"{x.Path} {x.NamingConvention}"));
}
