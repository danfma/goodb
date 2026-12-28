using System.Data.Common;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Providers.ConformanceTests.Schema.Coalescing;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 078: <c>??=</c> writes a value where none is stored and leaves the one that is, and <c>??</c> in a check is
/// judged by both databases alike.
/// </summary>
public sealed class CoalescingConformanceTests
{
    private const string Noted = """
        module app;

        create module app;
        create entity Task { id: Int @primary; note: String?; state: String?; }
        """;

    private const string Filled = """
        module app;

        insert Task t { t.id = 1 }
        insert Task t { t.id = 2 t.note = "mine" t.state = "open" }
        update Task t where t.id > 0 set { t.note ??= "none" t.state ??= t.note ?? "new" }
        """;

    private static readonly int[] LeaseIds = [1, 2];

    [Test]
    public async Task Fills_what_is_missing_and_leaves_what_is_there()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddLease(1, null, "a");
            await session.AddLease(2, "mine", "b");

            var changed = new List<string>
            {
                $"changed {await session.TouchLease(1, null)}",
                $"changed {await session.TouchLease(2, "other")}",
                $"changed {await session.TouchLease(1, "late")}",
            };

            foreach (var id in LeaseIds)
            {
                var lease = await session.LeaseById(id).SingleAsync();
                var touched = lease.TouchedAt is null ? "untouched" : "touched";
                changed.Add($"{lease.Note} {lease.Level} {lease.Title} {touched} v{lease.Version}");
            }

            return changed;
        });

        // A row counts as updated, and its version counts, even where each value was there.
        var expected = new[]
        {
            "changed 1",
            "changed 1",
            "changed 1",
            "none 2 a touched v2",
            "mine 3 b touched v1",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task The_left_side_of_an_upsert_is_the_stored_row()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.PutLease(1, "first");
            await session.PutLease(1, "second");
            await session.AddLease(2, null, "b");
            await session.PutLease(2, null);

            var first = await session.LeaseById(1).SingleAsync();
            var second = await session.LeaseById(2).SingleAsync();

            return [first.Note!, first.Title, second.Note!, second.Title];
        });

        var expected = new[] { "first", "new", "kept", "b" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // One statement reads and writes: the second waits for the first and then reads what it wrote.
    // The rows of a list meet a partial unique index whose condition has a fallback (055, 063).
    [Test]
    public async Task A_list_fills_what_is_missing_where_an_index_with_a_fallback_finds_the_row()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.SaveSlots([new NewSlot("a", null, null), new NewSlot("b", 9, 1)]);
            await session.SaveSlots([new NewSlot("a", null, 5), new NewSlot("b", 9, 6)]);

            // Too light for the index, so that nothing holds them to one row.
            await session.SaveSlots([new NewSlot("a", 1, 7), new NewSlot("a", 1, 8)]);

            return await session
                .Slots()
                .Select(x => $"{x.Code} {x.Weight} {x.Amount}")
                .ToListAsync();
        });

        var expected = new[] { "a  5", "b 9 1", "a 1 7", "a 1 8" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Two_at_the_same_time_do_not_overwrite_one_another()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await first.AddLease(1, null, "a");

        await using var transaction = await first.BeginTransactionAsync();
        await first.TouchLease(1, "first");
        var waiting = second.TouchLease(1, "second").AsTask();
        var isWaiting = await Task.WhenAny(waiting, Task.Delay(500)) != waiting;
        await transaction.CommitAsync();
        await waiting;

        var lease = await first.LeaseById(1).SingleAsync();

        await Assert.That(isWaiting).IsTrue();
        await Assert.That(lease.Note).IsEqualTo("first");
        await Assert.That(lease.Version).IsEqualTo(2);
    }

    // Each row breaks one check, or none: a check passes where its condition is unknown, so a missing value is closed
    // by the fallback.
    [Test]
    public async Task A_check_with_a_fallback_takes_and_refuses_the_same_rows()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var at = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            var rows = new (string Case, Func<int, Task> Add)[]
            {
                (
                    "missing",
                    id =>
                        session
                            .AddFallbacks(id, null, null, null, null, null, null, null, null)
                            .AsTask()
                ),
                (
                    "level",
                    id =>
                        session
                            .AddFallbacks(id, 6, null, null, null, null, null, null, null)
                            .AsTask()
                ),
                (
                    "ratio",
                    id =>
                        session
                            .AddFallbacks(id, null, 1.5, null, null, null, null, null, null)
                            .AsTask()
                ),
                (
                    "chain",
                    id =>
                        session
                            .AddFallbacks(id, null, null, 101, null, null, null, null, null)
                            .AsTask()
                ),
                (
                    "text",
                    id =>
                        session
                            .AddFallbacks(id, null, null, null, "", null, null, null, null)
                            .AsTask()
                ),
                (
                    "mail",
                    id =>
                        session
                            .AddFallbacks(id, null, null, null, null, "nobody", null, null, null)
                            .AsTask()
                ),
                (
                    "date",
                    id =>
                        session
                            .AddFallbacks(
                                id,
                                null,
                                null,
                                null,
                                null,
                                null,
                                new DateOnly(2023, 1, 1),
                                null,
                                null
                            )
                            .AsTask()
                ),
                (
                    "instant",
                    id =>
                        session
                            .AddFallbacks(id, null, null, null, null, null, null, at, null)
                            .AsTask()
                ),
                (
                    "condition",
                    id =>
                        session
                            .AddFallbacks(id, null, null, null, null, null, null, null, false)
                            .AsTask()
                ),
                (
                    "half",
                    id =>
                        session
                            .AddFallbacks(id, 3, null, null, null, null, null, null, null)
                            .AsTask()
                ),
                (
                    "within",
                    id =>
                        session
                            .AddFallbacks(
                                id,
                                5,
                                1.0,
                                100,
                                "x",
                                "a@b",
                                new DateOnly(2024, 1, 1),
                                at.AddYears(2),
                                true
                            )
                            .AsTask()
                ),
            };

            var answers = new List<string>();

            foreach (var (row, id) in rows.Select((x, i) => (x, i + 1)))
            {
                try
                {
                    await row.Add(id);
                    answers.Add($"{row.Case} taken");
                }
                catch (DbException)
                {
                    answers.Add($"{row.Case} refused");
                }
            }

            return answers;
        });

        var expected = new[]
        {
            "missing taken",
            "level refused",
            "ratio refused",
            "chain refused",
            "text refused",
            "mail refused",
            "date refused",
            "instant refused",
            "condition refused",
            "half taken",
            "within taken",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // Why '??' of a Decimal is refused in a check: SQLite compares the COALESCE of a text column as the text that it is,
    // where the column itself would be compared as a number.
    [Test]
    public async Task Sqlite_compares_a_fallback_over_a_text_column_otherwise_than_the_column()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();

        command.CommandText = """
            CREATE TABLE prices(price TEXT);
            INSERT INTO prices VALUES ('1');
            SELECT (price < 5) || ' ' || (COALESCE(price, 0) < 5) FROM prices;
            """;

        var answer = await command.ExecuteScalarAsync();

        await Assert.That((string)answer!).IsEqualTo("1 0");
    }

    // Why '??' of a Float is refused: a Float is rounded where a column or a literal is compared, and the literal that
    // a fallback gives is not, so it is not the Float that is compared with it.
    [Test]
    public async Task Sqlite_does_not_round_the_fallback_of_a_float()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();

        // The second is 0.1 as a Float holds it, which is what 'goodb_single' gives.
        command.CommandText = "SELECT COALESCE(NULL, 0.1) = 0.100000001490116119384765625";

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo(0L);
    }

    [Test]
    public async Task A_policy_with_a_fallback_shows_the_rows_it_holds()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var owner = new NpgsqlConnection(harness.ConnectionString);
        await owner.OpenAsync();
        var role = "reader_" + Guid.NewGuid().ToString("N");

        await ExecuteAsync(
            owner,
            $"""
            CREATE ROLE {role} NOLOGIN;
            GRANT USAGE ON SCHEMA coalescing TO {role};
            GRANT SELECT ON coalescing.shelf TO {role};
            INSERT INTO coalescing.shelf VALUES (1, NULL), (2, 'ann');
            SET ROLE {role};
            SELECT set_config('coalescing.reader', 'nobody', false);
            """
        );

        await using var command = new NpgsqlCommand("SELECT id FROM coalescing.shelf", owner);
        var id = await command.ExecuteScalarAsync();

        await ExecuteAsync(owner, $"RESET ROLE; DROP OWNED BY {role}; DROP ROLE {role};");

        await Assert.That(id).IsEqualTo(1);
    }

    // A data statement is read by the rules of a mutation, so it writes what the long form writes.
    [Test]
    public async Task A_data_statement_of_a_migration_fills_what_is_missing()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(Noted, Filled));

        await sqlite.AppliesAsync(Noted, Filled);

        var longForm = Filled
            .Replace("t.note ??= \"none\"", "t.note = t.note ?? \"none\"")
            .Replace("t.state ??=", "t.state = t.state ??");

        var script = ScriptOf(Filled);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(script).IsEqualTo(ScriptOf(longForm));
        await Assert.That(script).Contains("COALESCE");

        await Assert
            .That(await postgres.RowsAsync("SELECT note, state FROM app.task ORDER BY id"))
            .IsEquivalentTo(["none|new", "mine|open"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT note, state FROM \"app.task\" ORDER BY id"))
            .IsEquivalentTo(["none|new", "mine|open"]);
    }

    [Test]
    public async Task Coalesce_works_in_a_query_without_from_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddLease(1, null, "first");
            await session.AddLease(2, "mine", "second");

            var singleMissing = await session.LeaseNoteOrDefault(null);
            var singlePresent = await session.LeaseNoteOrDefault("given");
            var emptyMax = await session.LeaseFallbackSummary(null);

            await session.TouchLease(1, null);
            var afterTouch = await session.LeaseFallbackSummary(null);
            var named = await session.LeaseFallbackSummary("mine");

            return
            [
                singleMissing,
                singlePresent,
                $"{emptyMax.Label} {emptyMax.Highest} {string.Join(",", emptyMax.Titles)}",
                $"{afterTouch.Label} {afterTouch.Highest} {string.Join(",", afterTouch.Titles)}",
                $"{named.Label} {named.Highest} {string.Join(",", named.Titles)}",
            ];
        });

        var expected = new[] { "none", "given", "none 0 first", "none 2 first", "mine 2 second" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // Without the hashes of the files, which tell the two spellings apart.
    private static string ScriptOf(string statements)
    {
        var script = MigrationScript.Write(
            LanguageMigrations.Directory(Noted, statements).Sequence,
            AppliedDatabase.ToolVersion
        );

        return Regex.Replace(script.Script!, "sha256:[0-9a-f]+|'[0-9a-f]{64}'", "hash");
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
