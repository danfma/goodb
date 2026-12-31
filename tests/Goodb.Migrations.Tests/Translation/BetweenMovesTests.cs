using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

// Between two moves of one migration, a reference is written with a name that another entity may have where its owner
// still is.
public sealed class BetweenMovesTests
{
    [Test]
    public async Task A_reference_keeps_its_target_while_the_name_means_another_entity_beside_it()
    {
        var replay = MigrationReplay.Run(
            [
                Parsed(
                    1,
                    "create module a\ncreate entity Customer { id: Int @primary }\n"
                        + "create entity Client { id: Uuid @primary }\n"
                        + "create entity Order { id: Int @primary; customer: Customer }\ncreate module b\n"
                ),
                Parsed(
                    2,
                    "rename entity a.Customer to b.Client\nrename entity a.Order to b.Order\n"
                ),
            ],
            NamingConvention.SnakeCase
        );

        var between = replay.Steps.First(x => x.File.Path.Contains("0002")).After;

        var order = PhysicalLowering
            .TablesOf(
                between,
                [new NearbyState(replay.Final, [])],
                NamingConvention.SnakeCase,
                earlier: []
            )
            .Single(x => x.Declared.Table.Name == "order");

        var key = order.ForeignKeys.Single().Definition;

        await Assert.That(replay.Diagnostics).IsEmpty();
        await Assert.That($"{key.References.Schema}.{key.References.Name}").IsEqualTo("b.client");

        await Assert
            .That(order.Declared.Columns.Single(x => x.Name == "customer_id").DslType.ToString())
            .IsEqualTo("Int");
    }

    private static MigrationFile Parsed(int number, string text) =>
        MigrationParser.Parse($"migrations/{number:D4}_m{number}.goml", text);
}
