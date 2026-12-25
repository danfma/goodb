using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Several assemblies that register a schema make one snapshot, whatever order they load in.</summary>
public sealed class SchemaRegistrationTests
{
    private static readonly string[] BothSchemas = ["agenda", "planner"];
    private static readonly string[] EveryTable = ["agenda.event", "planner.label", "planner.task"];

    private static readonly SchemaSnapshot Planner = Snapshot("planner", "label", "task");
    private static readonly SchemaSnapshot Agenda = Snapshot("agenda", "event");

    [Test]
    public async Task Snapshots_add_up_in_an_order_of_their_own()
    {
        var oneWay = SchemaSnapshotRegistry.Combine([Planner, Agenda]);
        var other = SchemaSnapshotRegistry.Combine([Agenda, Planner]);

        await Assert.That(oneWay.Schemas).IsEquivalentTo(BothSchemas);
        await Assert.That(Tables(oneWay)).IsEquivalentTo(EveryTable);
        await Assert.That(SchemaDiffer.Diff(oneWay, other).IsEmpty).IsTrue();

        await Assert
            .That(string.Join(",", Tables(other)))
            .IsEqualTo(string.Join(",", Tables(oneWay)));
    }

    [Test]
    public async Task One_snapshot_stays_as_it_was_registered()
    {
        await Assert.That(SchemaSnapshotRegistry.Combine([Planner])).IsSameReferenceAs(Planner);
    }

    [Test]
    public async Task A_table_declared_by_two_assemblies_is_refused_by_name()
    {
        await Assert
            .That(() => SchemaSnapshotRegistry.Combine([Planner, Snapshot("planner", "task")]))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("planner.task");
    }

    private static SchemaSnapshot Snapshot(string schema, params string[] tables) =>
        new(1, [schema], [.. tables.Select(x => new TableSnapshot(schema, x, [], []))]);

    private static string[] Tables(SchemaSnapshot snapshot) =>
        [.. snapshot.Tables.Select(x => $"{x.Schema}.{x.Name}")];
}
