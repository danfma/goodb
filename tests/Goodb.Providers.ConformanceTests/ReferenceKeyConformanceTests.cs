using Goodb.Providers.ConformanceTests.Schema.Refs;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A key declared on its entity, <c>@primary(code)</c>, is joined as any other key.</summary>
public sealed class ReferenceKeyConformanceTests
{
    [Test]
    public async Task A_query_navigates_to_an_entity_whose_key_is_declared_on_it()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddCountry(55);
            await session.NameCountry(55, "Brazil");
            await session.AddCity(1, 55);

            var filtered = await session.CitiesOfCountry("Brazil").ToListAsync();
            var composed = await session.CityCountries().ToListAsync();
            var shaped = await session.CityShapes().ToListAsync();
            var countries = await session.CountryShapes().ToListAsync();

            return
            [
                .. filtered.Select(x => $"{x.Id} in {x.Country.Code}"),
                .. composed.Select(x => $"{x.City} in {x.Country}"),
                .. shaped.Select(x => $"{x.Id} in {x.Country.Code} {x.Country.Name}"),
                .. countries.Select(x =>
                    $"{x.Code} has {string.Join(",", x.Cities.Select(c => c.Id))}"
                ),
            ];
        });

        var expected = new[] { "1 in 55", "1 in Brazil", "1 in 55 Brazil", "55 has 1" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_with_binding_holds_the_key_declared_on_its_entity()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddCountryWithCity(44, 7);

            var countries = await session.CountryShapes().ToListAsync();

            return
            [
                .. countries.Select(x =>
                    $"{x.Code} has {string.Join(",", x.Cities.Select(c => c.Id))}"
                ),
            ];
        });

        var expected = new[] { "44 has 7" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task An_entity_whose_key_is_declared_on_it_is_read_by_key_and_equal_by_it()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddCountry(55);
            await session.NameCountry(55, "Brazil");

            var first = (await session.GetAsync(new CountryKey(55)))!;
            var second = (await session.GetAsync(new CountryKey(55)))!;

            return
            [
                $"{first.Code} {first.Name}",
                $"equal {first.Equals(second)}",
                $"same hash {first.GetHashCode() == second.GetHashCode()}",
            ];
        });

        var expected = new[] { "55 Brazil", "equal True", "same hash True" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }
}
