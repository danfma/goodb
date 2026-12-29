using System.Data.Common;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.MatchedBy;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Issue #26: a key repeated in the list of an <c>else update</c> throws <see cref="DuplicateKeyInListException"/>
/// across every form on PostgreSQL and SQLite, while plain <c>insert</c> and non-duplicate <c>21000</c> failures
/// keep the provider exception.
/// </summary>
public sealed class DuplicateKeyInListConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Unconditional_else_update_forms_throw_DuplicateKeyInListException_and_write_nothing(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        ReadingInput[] items =
        [
            new(1, 10, "first"),
            new(2, 20, "second"),
            new(1, 30, "duplicate"),
            new(1, 40, "third"),
        ];

        // 1. Count (no returning)
        var countFailure = await Assert
            .That(async () => await session.UpsertReadingsCount(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            countFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: false
        );

        // 2. Unordered returning
        var unorderedFailure = await Assert
            .That(async () => await session.UpsertReadingsReturning(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            unorderedFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: false
        );

        // 3. Ordered returning (order by row)
        var orderedFailure = await Assert
            .That(async () => await session.UpsertReadingsOrdered(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            orderedFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: false
        );

        await Assert.That(await session.AllReadings().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Conditional_else_update_forms_throw_DuplicateKeyInListException_with_second_item_position(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.RecordReadingDiscard(10, 50, "stored");

        ReadingInput[] items =
        [
            new(99, 10, "collateral"),
            new(10, 10, "refused-first"),
            new(88, 20, "middle"),
            new(10, 20, "refused-second"),
            new(10, 30, "refused-third"),
        ];

        // 1. Conditional count (no returning)
        var countFailure = await Assert
            .That(async () => await session.RecordReadingsDiscardCount(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            countFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 3,
            expectPositionOnPostgres: true
        );

        // 2. Conditional returning (else discard, unordered)
        var discardFailure = await Assert
            .That(async () => await session.RecordReadingsDiscard(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            discardFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 3,
            expectPositionOnPostgres: true
        );

        // 3. Conditional returning (else discard, order by row)
        var discardOrderedFailure = await Assert
            .That(async () => await session.RecordReadingsDiscardOrdered(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            discardOrderedFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 3,
            expectPositionOnPostgres: true
        );

        // 4. Conditional returning (else keep, unordered)
        var keepFailure = await Assert
            .That(async () => await session.RecordReadingsKeep(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            keepFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 3,
            expectPositionOnPostgres: true
        );

        // 5. Conditional returning (else keep, order by row)
        var keepOrderedFailure = await Assert
            .That(async () => await session.RecordReadingsKeepOrdered(items))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            keepOrderedFailure!,
            provider,
            entity: "matched_by.Reading",
            members: ["id"],
            parameter: "rows",
            expectedPositionOnSqlite: 3,
            expectPositionOnPostgres: true
        );

        var stored = await session.AllReadings().ToListAsync();
        await Assert.That(stored.Count).IsEqualTo(1);
        await Assert.That(stored[0].Val).IsEqualTo("stored");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Partial_unique_index_else_update_with_and_without_if_throws_DuplicateKeyInListException(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Inactive duplicates stay accepted.
        await session.UpsertCouponsCount([
            new CouponInput(1, "SAVE10", false, "inactive-1"),
            new CouponInput(2, "SAVE10", false, "inactive-2"),
        ]);

        CouponInput[] activeDup =
        [
            new(10, "OTHER", true, "ok"),
            new(11, "SECRET-COUPON-777", true, "first"),
            new(12, "SECRET-COUPON-777", true, "second"),
        ];

        // Unconditional partial index
        var unconditional = await Assert
            .That(async () => await session.UpsertCouponsCount(activeDup))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            unconditional!,
            provider,
            entity: "matched_by.Coupon",
            members: ["code"],
            parameter: "coupons",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: false
        );

        await Assert.That(unconditional!.Message).DoesNotContain("SECRET-COUPON-777");

        // Conditional partial index
        var conditional = await Assert
            .That(async () => await session.UpsertCouponsIf(activeDup))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            conditional!,
            provider,
            entity: "matched_by.Coupon",
            members: ["code"],
            parameter: "coupons",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: true
        );

        await Assert.That(conditional!.Message).DoesNotContain("SECRET-COUPON-777");

        var stored = await session.AllCoupons().ToListAsync();
        await Assert.That(stored.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Composite_key_reports_all_matched_by_members_and_never_includes_key_values_in_message(
        string provider
    )
    {
        const string SecretPath = "/private/user-token-9f4e2a";

        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateSite(1, "main");

        SitePageInput[] pages =
        [
            new(1, "/public", 1),
            new(2, SecretPath, 5),
            new(3, SecretPath, 10),
        ];

        var unconditional = await Assert
            .That(async () => await session.UpsertSitePages(1, pages))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            unconditional!,
            provider,
            entity: "matched_by.SitePage",
            members: ["site", "path"],
            parameter: "pages",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: false
        );

        await Assert.That(unconditional!.Message).DoesNotContain(SecretPath);

        var conditional = await Assert
            .That(async () => await session.UpsertSitePagesIf(1, pages))
            .Throws<DuplicateKeyInListException>();

        await AssertDuplicate(
            conditional!,
            provider,
            entity: "matched_by.SitePage",
            members: ["site", "path"],
            parameter: "pages",
            expectedPositionOnSqlite: 2,
            expectPositionOnPostgres: true
        );

        await Assert.That(conditional!.Message).DoesNotContain(SecretPath);
        await Assert.That(await session.AllSitePages().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Plain_list_insert_keeps_provider_exception_for_duplicate_keys(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        ReadingInput[] duplicate = [new(1, 10, "a"), new(1, 20, "b")];

        var failure = await Assert
            .That(async () => await session.AddReadingsPlain(duplicate))
            .Throws<DbException>();

        if (provider == "postgres")
        {
            var pg = (PostgresException)failure!;
            await Assert.That(pg.SqlState).IsEqualTo(PostgresErrorCodes.UniqueViolation);
        }
        else
        {
            var sqlite = (SqliteException)failure!;
            await Assert.That(sqlite.SqliteErrorCode).IsEqualTo(19);
        }

        await Assert.That(await session.AllReadings().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Batch_atomic_checkpoint_and_callers_transaction_throw_DuplicateKeyInListException_and_write_nothing(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        ReadingInput[] duplicate = [new(1, 10, "first"), new(1, 20, "second")];

        // 1. atomic (preceding insert + list else update in one StatementBatch)
        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            await Assert
                .That(async () =>
                    await session.AtomicSiteAndUpsertReadings(1, "atomic-site", duplicate)
                )
                .Throws<DuplicateKeyInListException>();

            await Assert.That(await session.AllSites().ToListAsync()).IsEmpty();
            await Assert.That(await session.AllReadings().ToListAsync()).IsEmpty();
        }

        // 2. atomic(mode: "checkpoint") inside a session transaction: rolls back the checkpoint only.
        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            await using var tx = await session.BeginTransactionAsync();
            await session.CreateSite(10, "kept-before-checkpoint");

            await Assert
                .That(async () =>
                    await session.CheckpointSiteAndUpsertReadings(11, "rolled-back", duplicate)
                )
                .Throws<DuplicateKeyInListException>();

            await tx.CommitAsync();

            var sites = await session.AllSites().ToListAsync();
            await Assert.That(sites.Select(x => x.Id).SequenceEqual([10])).IsTrue();
            await Assert.That(await session.AllReadings().ToListAsync()).IsEmpty();
        }

        // 3. Caller's transaction: checkpoint rolls back cleanly and caller commits prior work.
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        await caller.NoteAsync("before");

        await using (var session = caller.Session())
        {
            await Assert
                .That(async () =>
                    await session.CheckpointSiteAndUpsertReadings(
                        20,
                        "caller-rolled-back",
                        duplicate
                    )
                )
                .Throws<DuplicateKeyInListException>();
        }

        await caller.NoteAsync("after");
        await caller.CommitAsync();

        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);

        await using (var check = await harness.Factory.OpenSessionAsync())
        {
            var sites = await check.AllSites().ToListAsync();
            await Assert.That(sites.Select(x => x.Id).SequenceEqual([10])).IsTrue();
            await Assert.That(await check.AllReadings().ToListAsync()).IsEmpty();
        }
    }

    [Test]
    public async Task PostgreSql_21000_from_other_causes_is_not_reported_as_DuplicateKeyInListException()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        // 1. Raw SQL scalar subquery returning two rows raises 21000 -> must stay PostgresException.
        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            var rawFailure = await Assert
                .That(async () =>
                    await session.QuerySingleOrDefaultAsync(
                        new CompiledQuery<int>(
                            new PreparedStatement(
                                "SELECT (SELECT x FROM (VALUES (1), (2)) AS t(x))"
                            ),
                            r => r.GetValue<int>(0)
                        )
                    )
                )
                .Throws<PostgresException>();

            await Assert
                .That(rawFailure!.SqlState)
                .IsEqualTo(PostgresErrorCodes.CardinalityViolation);
        }

        // 2. StatementBatch where an earlier command raises 21000 while a later command has DuplicateKeyInList set.
        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            var batch = new StatementBatch();

            batch.AddRow(
                new PreparedStatement("SELECT (SELECT x FROM (VALUES (1), (2)) AS t(x))"),
                r => r.GetValue<int>(0)
            );

            batch.AddCount(
                new PreparedStatement("SELECT 1")
                {
                    DuplicateKeyInList = static cause => new DuplicateKeyInListException(
                        "matched_by.Reading",
                        ["id"],
                        position: null,
                        parameter: "rows",
                        innerException: cause
                    ),
                }
            );

            var batchFailure = await Assert
                .That(async () => await session.ExecuteBatchAsync(batch))
                .Throws<PostgresException>();

            await Assert
                .That(batchFailure!.SqlState)
                .IsEqualTo(PostgresErrorCodes.CardinalityViolation);
        }

        // 3. List else update calling a database function: function's 21000 stays PostgresException,
        //    while duplicate key in the same mutation still throws DuplicateKeyInListException with position.
        await harness.ExecuteAsync(
            """
            CREATE OR REPLACE FUNCTION public.goodb_fold(val text) RETURNS text AS $$
            BEGIN
              IF val = 'boom-21000' THEN
                RETURN (SELECT x FROM (VALUES ('a'), ('b')) AS t(x));
              END IF;
              RETURN lower(val);
            END;
            $$ LANGUAGE plpgsql;
            """
        );

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            var funcFailure = await Assert
                .That(async () =>
                    await session.UpsertReadingsWithFunc([
                        new ReadingInput(1, 10, "ok"),
                        new ReadingInput(2, 20, "boom-21000"),
                    ])
                )
                .Throws<PostgresException>();

            await Assert
                .That(funcFailure!.SqlState)
                .IsEqualTo(PostgresErrorCodes.CardinalityViolation);

            var dupFailure = await Assert
                .That(async () =>
                    await session.UpsertReadingsWithFunc([
                        new ReadingInput(1, 10, "a"),
                        new ReadingInput(2, 20, "b"),
                        new ReadingInput(1, 30, "c"),
                    ])
                )
                .Throws<DuplicateKeyInListException>();

            await Assert.That(dupFailure!.Position).IsEqualTo(2);
            await Assert.That(dupFailure.Entity).IsEqualTo("matched_by.Reading");
            await Assert.That(dupFailure.Members.SequenceEqual(["id"])).IsTrue();
        }

        // 4. Single-item list else update where a trigger raises 21000 -> cannot be duplicate key in a 1-item list.
        await harness.ExecuteAsync(
            """
            CREATE FUNCTION matched_by.raise_21000_trigger() RETURNS trigger AS $$
            BEGIN
              IF NEW.val = 'trigger-21000' THEN
                RAISE EXCEPTION 'trigger cardinality error' USING ERRCODE = '21000';
              END IF;
              RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER reading_raise_21000
              BEFORE INSERT ON matched_by.reading
              FOR EACH ROW EXECUTE FUNCTION matched_by.raise_21000_trigger();
            """
        );

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            var singleItemTrigger = await Assert
                .That(async () =>
                    await session.UpsertReadingsCount([new ReadingInput(1, 10, "trigger-21000")])
                )
                .Throws<PostgresException>();

            await Assert
                .That(singleItemTrigger!.SqlState)
                .IsEqualTo(PostgresErrorCodes.CardinalityViolation);

            // Multi-item list with distinct keys where DuplicateKeyInList is active: trigger's 21000 carries CONTEXT
            // (PostgresException.Where) and must not be mistaken for a duplicate key in the list.
            var multiItemTrigger = await Assert
                .That(async () =>
                    await session.UpsertReadingsCount([
                        new ReadingInput(1, 10, "ok"),
                        new ReadingInput(2, 20, "trigger-21000"),
                    ])
                )
                .Throws<PostgresException>();

            await Assert
                .That(multiItemTrigger!.SqlState)
                .IsEqualTo(PostgresErrorCodes.CardinalityViolation);
        }
    }

    private static async Task AssertDuplicate(
        DuplicateKeyInListException failure,
        string provider,
        string entity,
        IReadOnlyList<string> members,
        string parameter,
        int expectedPositionOnSqlite,
        bool expectPositionOnPostgres
    )
    {
        await Assert.That(failure.Entity).IsEqualTo(entity);
        await Assert.That(failure.Members.SequenceEqual(members)).IsTrue();
        await Assert.That(failure.Message).Contains(entity);
        await Assert.That(failure.Message).Contains(string.Join(", ", members));
        await Assert.That(failure.Message).Contains($"Parameter '{parameter}'");

        if (provider == "postgres")
        {
            await Assert.That(failure.InnerException).IsAssignableTo<PostgresException>();

            if (expectPositionOnPostgres)
            {
                await Assert.That(failure.Position).IsEqualTo(expectedPositionOnSqlite);
                await Assert.That(failure.Message).Contains($"index {expectedPositionOnSqlite}");
            }
            else
            {
                await Assert.That(failure.Position).IsNull();
            }
        }
        else
        {
            await Assert.That(failure.InnerException).IsAssignableTo<SqliteException>();
            await Assert.That(failure.Position).IsEqualTo(expectedPositionOnSqlite);
            await Assert.That(failure.Message).Contains($"index {expectedPositionOnSqlite}");
        }
    }
}
