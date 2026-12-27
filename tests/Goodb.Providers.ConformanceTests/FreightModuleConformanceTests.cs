using Goodb.Providers.ConformanceTests.Schema.FreightNorth;
using Goodb.Providers.ConformanceTests.Schema.FreightSouth;
using Mark = Goodb.Providers.ConformanceTests.Schema.FreightBase.Mark;
using NorthLeg = Goodb.Providers.ConformanceTests.Schema.FreightNorth.Leg;
using SouthLeg = Goodb.Providers.ConformanceTests.Schema.FreightSouth.Leg;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Collections with tables (048) across modules and files (049), with the lengths of the members of a struct (066).
/// </summary>
public sealed class FreightModuleConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Structs_and_owners_of_one_name_keep_their_own_tables(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.NorthAddRoute(1, [new NorthLeg("Oslo", 1), new NorthLeg("Kiel", 2)]);
        await session.NorthAddLeg(1, new NorthLeg("Riga", 3));
        await session.SouthAddRoute(1, new Dictionary<string, SouthLeg> { ["a"] = new(7) });

        var north = (await session.NorthRoutes().ToListAsync()).Single();
        var south = (await session.SouthRoutes().ToListAsync()).Single();

        await Assert
            .That(string.Join(",", north.Legs.Select(x => x.Port)))
            .IsEqualTo("Oslo,Kiel,Riga");
        await Assert.That(south.Legs["a"].Quay).IsEqualTo(7);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_length_of_a_member_of_a_struct_is_kept_by_the_table_of_the_items(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.NorthAddRoute(1, [new NorthLeg("O", 1)]))
            .ThrowsException();
        await Assert
            .That(async () => await session.NorthAddRoute(2, [new NorthLeg("Bergen", 1)]))
            .ThrowsException();

        // The route goes with the items that are refused.
        await Assert.That((await session.NorthRoutes().ToListAsync()).Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_collections_of_an_abstract_entity_of_another_module_are_of_its_heir(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.NorthAddCrate(1, new HashSet<string> { "cold" }, [new Mark("red")]);

        var crate = (await session.NorthCrates().ToListAsync()).Single();

        await Assert.That(crate.Tags.SetEquals(["cold"])).IsTrue();
        await Assert.That(crate.Marks.Single().Colour).IsEqualTo("red");

        await session.NorthDropCrate(1);
        await session.NorthAddCrate(1, new HashSet<string>(), []);

        var again = (await session.NorthCrates().ToListAsync()).Single();

        // Nothing of the crate that was deleted is left for the one of the same key.
        await Assert.That(again.Tags.Count).IsEqualTo(0);
        await Assert.That(again.Marks.Count).IsEqualTo(0);
    }
}
