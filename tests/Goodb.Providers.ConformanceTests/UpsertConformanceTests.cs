using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Stockroom;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>insert … on conflict</c> (023).</summary>
public sealed class UpsertConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Update_inserts_a_new_key_and_changes_the_stored_row_after(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.ReceiveProduct(1, "nail", 0.10m, 100);
        var updated = await session.ReceiveProduct(1, "ignored name", 0.25m, 20);

        await Assert.That(inserted.UnitsInStock).IsEqualTo(100);
        await Assert.That(inserted.UnitPrice).IsEqualTo(0.10m);
        await Assert.That(updated.Name).IsEqualTo("nail");
        await Assert.That(updated.UnitPrice).IsEqualTo(0.25m);
        await Assert.That(updated.UnitsInStock).IsEqualTo(120);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Update_subtracts_and_computes_from_the_stored_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.ShipProduct(1, "screw", 5);
        await session.ReceiveProduct(2, "bolt", 1m, 50);
        var updated = await session.ShipProduct(2, "other", 8);

        await Assert.That(inserted.UnitsInStock).IsEqualTo(0);
        await Assert.That(inserted.Note).IsNull();
        await Assert.That(updated.UnitsInStock).IsEqualTo(42);
        await Assert.That(updated.Note).IsEqualTo("bolt shipped");

        await foreach (var product in session.StockroomProduct(2))
        {
            await Assert.That(product.Touched).IsNotNull();
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_unique_member_is_a_conflict_key_and_the_result_is_the_stored_key(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.RepriceByName(1, "glue", 2.5m);
        var second = await session.RepriceByName(2, "glue", 1.25m);

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(second).IsEqualTo(1);

        await foreach (var product in session.StockroomProduct(1))
        {
            await Assert.That(product.UnitPrice).IsEqualTo(3.75m);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignore_returns_null_when_the_row_existed_and_leaves_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.RegisterProduct(1, "nail");
        var again = await session.RegisterProduct(1, "changed");

        await Assert.That(inserted!.Name).IsEqualTo("nail");
        await Assert.That(again).IsNull();

        await foreach (var product in session.StockroomProduct(1))
        {
            await Assert.That(product.Name).IsEqualTo("nail");
        }

        await Assert.That(await session.RegisterProductName(2, "screw")).IsEqualTo(2);
        await Assert.That(await session.RegisterProductName(3, "screw")).IsNull();

        var summary = await session.RegisterProductSummary(4, "bolt");

        await Assert.That(summary!.Name).IsEqualTo("bolt");
        await Assert.That(await session.RegisterProductSummary(4, "bolt")).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_on_another_unique_key_is_an_error(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.ReceiveProduct(1, "nail", 1m, 1);

        await Assert
            .That(async () => await session.ReceiveProduct(2, "nail", 1m, 1))
            .Throws<System.Data.Common.DbException>();

        await Assert
            .That(async () => await session.RegisterProduct(3, "nail"))
            .Throws<System.Data.Common.DbException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_a_reference_and_a_member_is_matched_in_any_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddWarehouse(1, "Porto");
        await session.AddWarehouse(2, "Recife");

        var first = await session.StockShelf(10, 1, "A1", 5);
        var second = await session.StockShelf(11, 1, "A1", 3);
        var elsewhere = await session.StockShelf(12, 2, "A1", 4);

        await Assert.That(first.Quantity).IsEqualTo(5);
        await Assert.That(second.Id).IsEqualTo(10);
        await Assert.That(second.Quantity).IsEqualTo(8);
        await Assert.That(elsewhere.Quantity).IsEqualTo(4);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_holds_the_stored_key_and_a_last_ignore_may_be_null(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.StockNewShelf(1, "Porto", 10, "A1", 5);
        var ignored = await session.StockNewShelf(1, "Lisboa", 11, "A1", 9);

        await Assert.That(inserted).IsEqualTo(5);
        await Assert.That(ignored).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_compound_type_is_added_to_the_stored_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.CountHit("a", 0.1m);
        var hits = await session.CountHit("a", 0.2m);

        await Assert.That(hits).IsEqualTo(2);

        await foreach (var tally in session.Tally("a"))
        {
            await Assert.That(tally.Total).IsEqualTo(0.3m);
            await Assert.That(tally.Label).IsEqualTo("xx");
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignore_does_not_touch_the_concurrency_token(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var created = await session.CreateDocument(1, "first");

        await Assert.That(await session.CreateDocument(1, "second")).IsNull();
        await Assert.That(created!.Version).IsEqualTo(0);

        await foreach (var document in session.Document(1))
        {
            await Assert.That(document.Body).IsEqualTo("first");
            await Assert.That(document.Version).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_update_adds_one_to_the_version(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.SaveDocument(1, "first");
        var onConflict = await session.SaveDocument(1, "second");
        var edited = await session.EditDocument(1, 1, "third");
        var stale = await session.EditDocument(1, 1, "lost");
        var rows = await session.TouchDocuments("fourth");

        await Assert.That(inserted).IsEqualTo(0);
        await Assert.That(onConflict).IsEqualTo(1);
        await Assert.That(edited).IsEqualTo(2);
        await Assert.That(stale).IsNull();
        await Assert.That(rows).IsEqualTo(1);

        await foreach (var document in session.Document(1))
        {
            await Assert.That(document.Body).IsEqualTo("fourth");
            await Assert.That(document.Version).IsEqualTo(3);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_overwritten_version_is_counted_from(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.ImportDocument(7, "kept", 41);

        await Assert.That(await session.SaveDocument(7, "changed")).IsEqualTo(42);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_writes_the_version_over_a_table_without_a_default(string provider)
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);
        var table = provider == "postgres" ? "stockroom.document" : "\"stockroom.document\"";

        await harness.ExecuteAsync(
            (provider == "postgres" ? "CREATE SCHEMA stockroom; " : string.Empty)
                + $"CREATE TABLE {table} (id integer PRIMARY KEY, body text NOT NULL, version integer NOT NULL)"
        );
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.SaveDocument(1, "first")).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_takes_part_in_the_transaction_of_the_session(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CountHit("a", 1m);
        }

        await Assert.That(await session.CountHit("a", 1m)).IsEqualTo(1);
    }

    [Test]
    public async Task Sessions_that_upsert_one_key_at_the_same_time_lose_nothing()
    {
        const int sessions = 6;
        const int perSession = 40;

        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var writers = Enumerable
            .Range(0, sessions)
            .Select(_ =>
                Task.Run(async () =>
                {
                    await using var session = await harness.Factory.OpenSessionAsync();

                    for (var i = 0; i < perSession; i++)
                    {
                        await session.CountHit("shared", 1m);
                    }
                })
            );

        await Task.WhenAll(writers);

        await using var reader = await harness.Factory.OpenSessionAsync();
        var tallies = new List<Tally>();

        await foreach (var tally in reader.Tally("shared"))
        {
            tallies.Add(tally);
        }

        await Assert.That(tallies.Single().Hits).IsEqualTo(sessions * perSession);
        await Assert.That(tallies.Single().Total).IsEqualTo((decimal)(sessions * perSession));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_and_a_member_of_one_name_do_not_mix(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddHits(name: "a", hits: 3, total: 1.5m);
        await session.AddHits(name: "b", hits: 100, total: 100m);
        var updated = await session.AddHits(name: "a", hits: 4, total: 2m);

        await Assert.That(updated.Hits).IsEqualTo(7);
        await Assert.That(updated.Total).IsEqualTo(3.5m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_name_of_the_database_or_of_the_generator_is_a_parameter(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.MergeWithReservedNames("a", 1, 0, 2m, "x", 0, 0, 0);
        var updated = await session.MergeWithReservedNames("a", 2, 3, 4m, "y", 5, 6, 7);

        await Assert.That(updated.Hits).IsEqualTo(1 + 2 + 3 + 5 + 6 + 7);
        await Assert.That(updated.Total).IsEqualTo(6m);
        await Assert.That(updated.Label).IsEqualTo("xy");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_named_excluded_is_the_value_it_holds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.ShelveInExcludedWarehouse(3, 1, "a", 10);
        var updated = await session.ShelveInExcludedWarehouse(3, 2, "a", 99);

        await Assert.That(inserted).IsEqualTo(10);
        await Assert.That(updated).IsEqualTo(13);
    }

    // ON CONFLICT watches the key it names only, so another session's insert of the same new row can be met on the
    // other unique key first. That insert is committed by then, so the call run again finds the row.
    [Test]
    public async Task With_a_second_unique_key_a_call_that_fails_succeeds_when_run_again()
    {
        const int sessions = 8;
        const int mostKeys = 2000;

        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var writers = new List<ISession>();

        for (var i = 0; i < sessions; i++)
        {
            writers.Add(await harness.Factory.OpenSessionAsync());
        }

        var keys = 0;
        var runAgain = 0;

        while (keys < mostKeys && runAgain == 0)
        {
            var id = ++keys;

            await Task.WhenAll(
                writers.Select(async session =>
                {
                    try
                    {
                        await session.ReceiveProduct(id, $"n{id}", 1m, 1);
                    }
                    catch (PostgresException e)
                        when (e.SqlState == PostgresErrorCodes.UniqueViolation)
                    {
                        Interlocked.Increment(ref runAgain);
                        await session.ReceiveProduct(id, $"n{id}", 1m, 1);
                    }
                })
            );
        }

        foreach (var session in writers)
        {
            await session.DisposeAsync();
        }

        await Assert.That(runAgain).IsGreaterThan(0);

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT count(*), min(units_in_stock), max(units_in_stock) FROM stockroom.product"
                )
            )
            .IsEquivalentTo([$"{keys} {sessions} {sessions}"]);
    }
}
