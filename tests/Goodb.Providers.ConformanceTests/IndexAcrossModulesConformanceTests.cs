using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.IndexDefaults;
using Goodb.Providers.ConformanceTests.Schema.IndexRemote;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 063 beside 049 (names across modules) and 066 (defaults of functions, lengths).
/// </summary>
public sealed class IndexAcrossModulesConformanceTests
{
    [Test]
    [Arguments(
        "postgres",
        "SELECT schemaname || ' ' || indexname FROM pg_indexes WHERE tablename = 'voucher' "
            + "AND schemaname LIKE 'index\\_%' "
            + "AND indexname <> 'voucher_pkey' ORDER BY indexname",
        "index_apart voucher_code_key, index_apart voucher_issued_at_idx, index_apart voucher_live"
    )]
    [Arguments(
        "sqlite",
        "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'index_apart.voucher' "
            + "AND sql IS NOT NULL ORDER BY name",
        "index_apart.voucher_code_key, index_apart.voucher_issued_at_idx, voucher_live"
    )]
    public async Task The_indexes_of_a_template_of_another_module_are_of_the_table_of_the_entity(
        string provider,
        string query,
        string expected
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        var indexes = await harness.RowsAsync(query);

        await Assert.That(string.Join(", ", indexes)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_finds_the_partial_unique_index_of_an_entity_of_another_module(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.IssueVoucher(1, "a", 10);
        var repeated = await session.IssueVoucher(2, "a", 20);
        await session.ReissueVoucher(3, "a", 30);
        await session.RetireVoucher(1);
        var after = await session.IssueVoucher(4, "a", 40);

        await Assert.That(first).IsNotNull();
        await Assert.That(repeated).IsNull();
        await Assert.That(after).IsNotNull();

        var rows = await harness.RowsAsync(
            $"SELECT id || ' ' || issued_at FROM {Table(provider, "index_apart", "voucher")} ORDER BY id"
        );

        await Assert.That(string.Join(", ", rows)).IsEqualTo("1 30, 4 40");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_that_a_function_fills_falls_under_the_partial_index_of_what_it_fills(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.AddItem(1, "one");
        var repeated = await session.AddItem(2, "two");
        var outside = await session.AddLabelled(3, "xyz", "one");
        var again = await session.AddLabelled(4, "xyz", "one");
        var anyway = await session.AddItemAnyway(5, "five");

        await Assert.That(first).IsNotNull();
        await Assert.That(repeated).IsNull();
        // 'ABC' with the label 'one' is outside the index over the label, and 'xyz' is the first inside it.
        await Assert.That(outside).IsNotNull();
        await Assert.That(again).IsNull();
        await Assert.That(anyway).IsNull();

        // What is not about a unique key is not ignored.
        await Assert
            .That(async () => await session.AddItemAnyway(6, "far too long"))
            .Throws<Exception>();

        var rows = await harness.RowsAsync(
            $"SELECT id || ' ' || code || ' ' || rank FROM {Table(provider, "index_defaults", "item")} ORDER BY id"
        );

        await Assert.That(string.Join(", ", rows)).IsEqualTo("1 ABC 5, 3 xyz 5");
    }

    private static string Table(string provider, string module, string name) =>
        provider == "postgres" ? $"{module}.{name}" : $"\"{module}.{name}\"";
}
