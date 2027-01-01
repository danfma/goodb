using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.RowMembers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 106: what a member that an extension computes of a row gives, on both databases.</summary>
public sealed class RowMemberConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_gives_what_its_body_written_by_hand_does(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var rows = await session.OfTheRow();

        await Assert.That(rows.Select(x => x.Net)).IsEquivalentTo([90.5m, 20m, 70m]);

        foreach (var row in rows)
        {
            await Assert.That(row.Net).IsEqualTo(row.NetByHand);
            await Assert.That(row.NetAgain).IsEqualTo(row.NetByHand);
            await Assert.That(row.IsOpen).IsEqualTo(row.IsOpenByHand);
            await Assert.That(row.Label).IsEqualTo(row.LabelByHand);
            await Assert.That(row.NoteSize).IsEqualTo(row.NoteSizeByHand);
            await Assert.That(row.Said).IsEqualTo(row.SaidByHand);
            await Assert.That(row.Kind).IsEqualTo("order");
            await Assert.That(row.Half).IsEqualTo(row.HalfByHand);
            await Assert.That(row.IsLate).IsEqualTo(row.IsLateByHand);
            await Assert.That(row.OfClient).IsEqualTo(row.OfClientByHand);
            await Assert.That(row.HasAgent).IsEqualTo(row.HasAgentByHand);
            await Assert.That(row.IsLarge).IsEqualTo(row.IsLargeByHand);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_filters_and_orders_as_its_body_does(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var rows = await session.Filtered(50m);
        var byHand = await session.FilteredByHand(50m);

        await Assert.That(rows.Select(x => x.Id).SequenceEqual([1, 3])).IsTrue();

        await Assert
            .That(rows.Select(x => (x.Id, x.Net)).SequenceEqual(byHand.Select(x => (x.Id, x.Net))))
            .IsTrue();

        var byConstant = await session.ByConstant();

        await Assert.That(byConstant.Select(x => x.Id).SequenceEqual([3, 2, 1])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_missing_where_the_row_is(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var rows = await session.ThroughReferences();

        await Assert.That(rows.All(x => x.FullName == x.ClientByHand)).IsTrue();
        await Assert.That(rows.All(x => x.AgentName == x.AgentByHand)).IsTrue();

        // The first has an agent with a manager, the second one without a city, and the third has none.
        await Assert
            .That(rows.Select(x => x.Place).SequenceEqual(["Recife", "nowhere", null]))
            .IsTrue();

        await Assert.That(rows.Select(x => x.IsKnown).SequenceEqual([true, false, null])).IsTrue();

        await Assert
            .That(rows.Select(x => x.ManagerName).SequenceEqual(["Bia Reis", null, null]))
            .IsTrue();

        await Assert
            .That(rows.Select(x => x.ManagerPlace).SequenceEqual(["nowhere", null, null]))
            .IsTrue();

        var joined = await session.ThroughAJoin();

        await Assert
            .That(joined.Select(x => x.Place).SequenceEqual(["Recife", "nowhere", null]))
            .IsTrue();

        await Assert
            .That(joined.Select(x => x.FullName).SequenceEqual(["Ana Lima", "Bia Reis", null]))
            .IsTrue();

        await Assert
            .That(joined.Select(x => x.IsKnown).SequenceEqual([true, false, null]))
            .IsTrue();

        var known = await session.KnownAgents();

        await Assert.That(known.Select(x => x.Id).SequenceEqual([1])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_has_it_by_its_name(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var rows = await session.AsAShape();

        await Assert.That(rows.Select(x => x.Net).SequenceEqual([90.5m, 20m, 70m])).IsTrue();
        await Assert.That(rows[0].Client.FullName).IsEqualTo("Caio Melo");
        await Assert.That(rows[0].Agent!.Place).IsEqualTo("Recife");
        await Assert.That(rows[0].Agent!.Manager!.FullName).IsEqualTo("Bia Reis");
        await Assert.That(rows[1].Agent!.Manager).IsNull();
        await Assert.That(rows[2].Agent).IsNull();
        await Assert.That(rows[0].Lines.Select(x => x.Cost)).IsEquivalentTo([21m, 2.5m]);
        await Assert.That(rows[2].Lines.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_has_members_of_its_own(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var rows = await session.OfAView();

        await Assert
            .That(
                rows.Select(x => (x.Id, x.Doubled, x.Text, x.FullName))
                    .SequenceEqual([(1, 200m, "first", "Caio Melo"), (3, 140m, "-", "Caio Melo")])
            )
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Aggregates_groups_and_queries_inside_read_it(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var lines = await session.OfTheLines();

        await Assert.That(lines.Select(x => x.Sum).SequenceEqual([23.5m, 0m, 0m])).IsTrue();
        await Assert.That(lines.All(x => x.Sum == x.ByHand && x.SumOfEach == x.ByHand)).IsTrue();

        await Assert
            .That(lines.Select(x => x.HasDear).SequenceEqual([true, false, false]))
            .IsTrue();

        await Assert.That(lines[0].Costs.SequenceEqual([2.5m, 21m])).IsTrue();
        await Assert.That(lines[0].Rows.Select(x => x.Cost).SequenceEqual([21m, 2.5m])).IsTrue();

        var openness = await session.ByOpenness();

        await Assert
            .That(
                openness
                    .Select(x => (x.IsOpen, x.Net, x.Count))
                    .SequenceEqual([(false, 20m, 1), (true, 160.5m, 2)])
            )
            .IsTrue();

        var byName = await session.ByClientName();

        await Assert.That(byName.Single().FullName).IsEqualTo("Caio Melo");
        await Assert.That(byName.Single().Net).IsEqualTo(180.5m);

        var named = await session.Named();

        await Assert
            .That(
                named
                    .Select(x => (x.Id, x.Net, x.Again, x.Place))
                    .SequenceEqual([(3, 70m, 140m, null), (1, 90.5m, 181m, "Recife")])
            )
            .IsTrue();

        await Assert.That((await session.ToldApart()).Count).IsEqualTo(2);

        var over = await session.OverAQuery();

        await Assert.That(over.Select(x => x.Net).SequenceEqual([90.5m, 70m])).IsTrue();
        await Assert.That((await session.IfAsked(null)).Count).IsEqualTo(3);
        await Assert.That((await session.IfAsked(80m)).Single().Id).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_mutation_reads_it_of_the_row_that_it_changes(string provider)
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        await session.Settle(80m);

        var settled = (await session.IfAsked(80m)).Single();

        await Assert.That(settled.Total).IsEqualTo(90.5m);
        await Assert.That(settled.Discount).IsNull();
        await Assert.That(settled.Note).IsEqualTo("first!");

        await session.PutLine(1, new OrderKey(1), 1m, 1);

        var lines = (await session.OfTheLines())[0];

        // The price is now 21, of which there are two.
        await Assert.That(lines.Costs.SequenceEqual([2.5m, 42m])).IsTrue();

        var counted = (await session.WithLinesOfCost()).Single();

        await Assert.That((counted.Id, counted.Lines)).IsEqualTo((1, 2));

        await session.DropLines(2.5m);

        await Assert.That((await session.OfTheLines())[0].Costs.SequenceEqual([42m])).IsTrue();

        await session.DropOrdersOf("Bia Reis");

        await Assert
            .That((await session.IfAsked(null)).Select(x => x.Id).SequenceEqual([1, 3]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_are_read_twice_are_read_in_each_place_where_it_is_pure(
        string provider
    )
    {
        await using var database = await FilledAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var twice = await session.MarkedTwice();

        await Assert.That(twice.Select(x => x.Size)).IsEquivalentTo([4, 4, 3, 3, 2, 2]);
        await Assert.That(twice.All(x => x.Size == x.ByCall)).IsTrue();
        await Assert.That(twice.Select(x => x.Mark).Distinct().Count()).IsEqualTo(6);

        // One that calls another function too has its rows held, so the two places have the same.
        var once = await session.MarkedOnce();

        await Assert.That(once.Select(x => (x.Mark, x.MarkAnew)).Distinct().Count()).IsEqualTo(3);
    }

    private static async Task<ProviderHarness> FilledAsync(string provider)
    {
        var database = await ProviderHarness.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        await session.AddClient(1, "Caio", "Melo");
        await session.AddAgent(2, "Bia", "Reis", null, null);
        await session.AddAgent(1, "Ana", "Lima", "Recife", new AgentKey(2));

        await session.AddOrder(
            1,
            100m,
            9.5m,
            false,
            "first",
            new DateOnly(2026, 7, 1),
            new ClientKey(1),
            new AgentKey(1)
        );

        await session.AddOrder(
            2,
            20m,
            null,
            true,
            "",
            new DateOnly(2026, 5, 1),
            new ClientKey(1),
            new AgentKey(2)
        );

        await session.AddOrder(
            3,
            70m,
            null,
            false,
            null,
            new DateOnly(2026, 1, 31),
            new ClientKey(1),
            null
        );

        await session.AddLine(1, new OrderKey(1), 10.5m, 2);
        await session.AddLine(2, new OrderKey(1), 2.5m, 1);

        return database;
    }
}
