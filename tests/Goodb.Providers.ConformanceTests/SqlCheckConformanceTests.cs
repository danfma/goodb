using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.SqlChecks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Checks written in SQL, and checks that one database alone holds (061).</summary>
public sealed class SqlCheckConformanceTests
{
    private const string Code = "12345678901";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_that_every_check_allows_is_taken(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBill(1, Code, 5, 1, 2, "paid");

        await Assert.That(await session.GetAsync(new BillKey(1))).IsNotNull();
    }

    [Test]
    [Arguments("postgres", "123", 5, 1, 2, "", "bill_code_length")]
    [Arguments("sqlite", "123", 5, 1, 2, "", "bill_code_length")]
    [Arguments("postgres", Code, 13, 1, 2, "", "bill_not_thirteen")]
    [Arguments("sqlite", Code, 13, 1, 2, "", "bill_not_thirteen")]
    [Arguments("postgres", Code, 5, 3, 2, "", "bill_dates")]
    [Arguments("sqlite", Code, 5, 3, 2, "", "bill_dates")]
    [Arguments("postgres", Code, 1000, 1, 2, "", "bill_bounded")]
    [Arguments("sqlite", Code, 1000, 1, 2, "", "bill_bounded")]
    [Arguments("postgres", Code, 5, 1, 2, "room 4", "bill_note")]
    [Arguments("sqlite", Code, 5, 1, 2, "room 4", "bill_note")]
    public async Task A_row_that_a_check_refuses_is_reported_by_its_name(
        string provider,
        string code,
        int amount,
        int issuedAt,
        int dueAt,
        string note,
        string name
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddBill(1, code, amount, issuedAt, dueAt, note))
            .ThrowsException()
            .And.HasMessageContaining(name);
    }

    [Test]
    [Arguments("abcdefghijk", 5, "bill_code_digits")]
    [Arguments(Code, -5, "bill_positive")]
    public async Task What_PostgreSQL_alone_holds_is_taken_by_SQLite(
        string code,
        int amount,
        string name
    )
    {
        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");
        await using var onPostgres = await postgres.Factory.OpenSessionAsync();
        await using var onSqlite = await sqlite.Factory.OpenSessionAsync();

        await onSqlite.AddBill(1, code, amount, 1, 2, "");

        await Assert
            .That(async () => await onPostgres.AddBill(1, code, amount, 1, 2, ""))
            .ThrowsException()
            .And.HasMessageContaining(name);
    }
}
