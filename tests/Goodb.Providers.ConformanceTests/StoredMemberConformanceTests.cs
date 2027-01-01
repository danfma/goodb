using System.Data.Common;
using System.Text.Json;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.StoredMembers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 116: a computed member that the database keeps, on both databases, beside the same one that it does not: each unit
/// gives the same of the two, and nothing that Goodb writes names the column.
/// </summary>
public sealed class StoredMemberConformanceTests
{
    private static readonly DateTime Noon = new(2026, 5, 1, 12, 0, 0);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_unit_gives_what_it_gives_without_the_column(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var later = Noon.AddHours(1);

        var kept = new List<object?>();
        var told = new List<object?>();

        var rows = new (
            int Id,
            string Code,
            DateTime? Paid,
            decimal Total,
            decimal? Discount,
            int Amount,
            string? Note
        )[]
        {
            (1, "Ab", null, 10.25m, null, 1, null),
            (2, "aC", later, 10.25m, 0.50m, 11, "a note"),
            (3, "d", Noon.AddDays(-1), 3m, 3m, 40, ""),
        };

        foreach (var x in rows)
        {
            kept.Add(
                await session.AddPayment(
                    x.Id,
                    x.Code,
                    Noon,
                    x.Paid,
                    x.Total,
                    x.Discount,
                    x.Amount,
                    x.Note
                )
            );

            told.Add(
                await session.AddReceipt(
                    x.Id,
                    x.Code,
                    Noon,
                    x.Paid,
                    x.Total,
                    x.Discount,
                    x.Amount,
                    x.Note
                )
            );
        }

        kept.Add(await session.PutPayment(4, "e", Noon, 7.5m, 12));
        told.Add(await session.PutReceipt(4, "e", Noon, 7.5m, 12));
        kept.Add(await session.PutPayment(5, "e", Noon, 8.5m, 2));
        told.Add(await session.PutReceipt(5, "e", Noon, 8.5m, 2));

        var list = new[]
        {
            new NewPayment(6, "f", later, 1m, 6),
            new NewPayment(7, "d", later, 99m, 7),
        };

        await session.PutPayments(list);
        await session.PutReceipts(list);

        kept.Add(await session.PayPayment(1, Noon.AddDays(2)));
        told.Add(await session.PayReceipt(1, Noon.AddDays(2)));

        await session.RaisePayments(9m);
        await session.RaiseReceipts(9m);

        kept.AddRange(await session.EveryPayment());
        told.AddRange(await session.EveryReceipt());
        kept.AddRange(await session.PaymentsSince(later, "small"));
        told.AddRange(await session.ReceiptsSince(later, "small"));
        kept.AddRange(await session.PaymentTotals());
        told.AddRange(await session.ReceiptTotals());

        await Assert.That(Said(kept)).IsEqualTo(Said(told));
        await Assert.That(kept.Count).IsGreaterThanOrEqualTo(15);

        // The row as its C# type has it is that of a table without the columns.
        var whole = (await session.WholePayment(2)).Single();

        await Assert
            .That(
                typeof(Payment)
                    .GetProperties()
                    .Select(x => x.Name)
                    .Order()
                    .SequenceEqual(typeof(Receipt).GetProperties().Select(x => x.Name).Order())
            )
            .IsTrue();

        await Assert.That(whole.Code).IsEqualTo("aC");

        await Assert
            .That((await session.GetAsync<Payment>(new PaymentKey(2)))!.Note)
            .IsEqualTo("a note");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_database_computes_the_columns_and_nobody_names_them_in_a_write(
        string provider
    )
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : Provider.Sqlite.GoodbSqlite.CreateSessionFactory(
                    harness.ConnectionString,
                    new Provider.Sqlite.SqliteOptions { LoggerFactory = log }
                );

        await using var session = await factory.OpenSessionAsync();

        await session.AddPayment(1, "Ab", Noon, null, 10.25m, 0.25m, 11, null);
        await session.PutPayment(2, "e", Noon, 7.5m, 12);
        await session.PutPayments([new NewPayment(3, "f", Noon, 1m, 6)]);
        await session.WholePayment(1);

        var written = log
            .Entries.Where(x => x.Properties.ContainsKey("Sql"))
            .Select(x => x.Sql)
            .Select(x => x.Split("RETURNING")[0])
            .ToList();

        await Assert.That(written.Count).IsGreaterThanOrEqualTo(4);

        foreach (var column in new[] { "\"moment\"", "\"net_total\"", "\"folded\"", "\"size\"" })
        {
            await Assert.That(string.Join('\n', written)).DoesNotContain(column);
        }

        var table =
            provider == "postgres" ? "stored_members.payment" : "\"stored_members.payment\"";

        await Assert
            .That(
                (
                    await harness.RowsAsync($"SELECT folded, size, label FROM {table} WHERE id = 1")
                ).Single()
            )
            .IsEqualTo((await harness.RowsAsync("SELECT 'ab', 'big', NULL")).Single());

        // The database refuses one that somebody else writes.
        await Assert
            .That(async () =>
                await harness.ExecuteAsync($"UPDATE {table} SET folded = 'x' WHERE id = 1")
            )
            .Throws<DbException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_unique_over_it_refuses_a_second_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddPayment(1, "Ab", Noon, null, 1m, null, 1, null);
        await session.AddPayment(2, "AB", Noon, null, 1m, null, 2, null);

        await Assert
            .That(async () => await session.AddPayment(3, "aB", Noon, null, 1m, null, 2, null))
            .Throws<DbException>();
    }

    // The first item has the key of the last one, and only what the column is computed from tells them apart.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_that_a_unique_over_it_discards_does_not_lend_its_place(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShifts([new NewShift(1, Noon, null)]);

        var added = await session.AddShifts([
            new NewShift(5, Noon.AddDays(-1), Noon),
            new NewShift(6, Noon.AddDays(1), null),
            new NewShift(5, Noon.AddDays(2), null),
        ]);

        await Assert.That(added.Select(x => x.Id).SequenceEqual([6, 5])).IsTrue();
    }

    private static string Said(IEnumerable<object?> rows) =>
        string.Join('\n', rows.Select(x => JsonSerializer.Serialize(x, x!.GetType())));
}
