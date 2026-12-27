using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Academic;
using Goodb.Providers.ConformanceTests.Schema.Platform;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The elements of a nested shape, as a type of the application.</summary>
public sealed record MenuLine(int Id, string Title);

/// <summary>049: two modules that refer to each other, on both databases.</summary>
public sealed class ModuleReferenceConformanceTests
{
    [Test]
    public async Task What_crosses_two_modules_is_written_and_read_the_same_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.OpenMenu(2, "bea", 2026, 2, 20, "lunch");
            await session.OpenMenu(1, "ana", 2026, 1, 10, "soup");
            await session.Settle(1, new ClassGroupKey(2026, 2));

            var menus = await session.MenusByOperator().ToListAsync();
            var operators = await session.OperatorsWithWork().ToListAsync();

            return
            [
                .. menus.Select(x =>
                    $"{x.Title}:{x.ClassGroup.Year}.{x.ClassGroup.Code}:{x.ClassGroup.Lead.Name}:"
                    + $"{x.Operator.Name}:{x.Operator.Home?.Title ?? "-"}"
                ),
                .. operators.Select(x =>
                    $"{x.Name}:{string.Join(",", x.Menus)}:{string.Join(",", x.Led.Select(y => y.Title))}"
                ),
            ];
        });

        string[] expected =
        [
            "soup:2026.1:ana:ana:lunch",
            "lunch:2026.2:bea:bea:-",
            "ana:MenuLine { Id = 10, Title = soup }:soup",
            "bea:MenuLine { Id = 20, Title = lunch }:lunch",
        ];

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    // 072: the statement of the insert calls the function of the other module, and so does the column.
    [Test]
    [Arguments("postgres", "academic.stamp")]
    [Arguments("sqlite", "\"academic.stamp\"")]
    public async Task A_default_that_calls_a_function_of_another_module_fills_the_member(
        string provider,
        string table
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddStamp(1);
        await harness.ExecuteAsync($"INSERT INTO {table} (id) VALUES (2)");

        var codes = await session.StampCodes().ToListAsync();

        await Assert.That(codes.Select(x => x.Code)).IsEquivalentTo(["a+b", "a+b"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_into_another_module_is_a_foreign_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.OpenMenu(1, "ana", 2026, 1, 10, "soup");

        await Assert
            .That(async () => await session.Settle(1, new ClassGroupKey(1999, 9)))
            .Throws<Exception>();
    }
}
