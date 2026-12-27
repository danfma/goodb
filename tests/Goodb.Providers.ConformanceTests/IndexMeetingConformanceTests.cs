using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.IndexMeetings;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 063 beside what came after it was written: missing values (052), column types (044), a connection of the
/// application (051) and conditions in SQL.
/// </summary>
public sealed class IndexMeetingConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_value_conflicts_with_no_row_of_a_partial_unique_index(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var missing = await session.SignUp(1, null);
        var missingAgain = await session.SignUp(2, null);
        var anyway = await session.SignUpAnyway(3, null);
        await session.SignUpAgain(4, null, "fourth");
        var given = await session.SignUp(5, "a@b.c");
        var repeated = await session.SignUp(6, "a@b.c");
        var repeatedAnyway = await session.SignUpAnyway(7, "a@b.c");
        await session.SignUpAgain(8, "a@b.c", "renamed");
        var sameKey = await session.SignUpAnyway(1, null);
        await session.LeavePerson(5);
        var after = await session.SignUp(9, "a@b.c");

        await Assert.That(missing).IsNotNull();
        await Assert.That(missingAgain).IsNotNull();
        await Assert.That(anyway).IsNotNull();
        await Assert.That(given).IsNotNull();
        await Assert.That(repeated).IsNull();
        await Assert.That(repeatedAnyway).IsNull();
        await Assert.That(sameKey).IsNull();
        await Assert.That(after).IsNotNull();

        var rows = await harness.RowsAsync(
            $"SELECT id || ' ' || name FROM {Table(provider, "person")} ORDER BY id"
        );

        await Assert
            .That(string.Join(", ", rows))
            .IsEqualTo("1 first, 2 first, 3 first, 4 fourth, 5 renamed, 9 first");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_partial_index_over_a_column_type_is_found_by_its_condition(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.ClaimAddress(1, "10.0.0.1", "gate");
        var repeated = await session.ClaimAddress(2, "10.0.0.1", "other");
        var local = await session.ClaimAddress(3, "127.0.0.1", "one");
        var localAgain = await session.ClaimAddress(4, "127.0.0.1", "two");
        var labelled = await session.ClaimLabel(5, "10.0.0.2", "gate");
        var unbound = await session.ClaimLabel(6, "0.0.0.0", "gate");
        await session.MoveLabel(7, "10.0.0.3", "gate");

        await Assert.That(first).IsNotNull();
        await Assert.That(repeated).IsNull();
        await Assert.That(local).IsNotNull();
        await Assert.That(localAgain).IsNotNull();
        await Assert.That(labelled).IsNull();
        await Assert.That(unbound).IsNotNull();

        var rows = await harness.RowsAsync(
            $"SELECT id || ' ' || CAST(address AS text) FROM {Table(provider, "host")} WHERE id = 1"
        );

        // PostgreSQL writes an inet with its mask when it is cast to a text.
        await Assert.That(rows.Single()).StartsWith("1 10.0.0.3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_target_finds_the_index_of_a_condition_in_SQL(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddSlot(1, 10, "open", 0);

        await session.PutSlotA(2, 10, "open");
        await session.PutSlotB(3, 10, "open");
        await session.PutSlotC(4, 10, "open");
        await session.PutSlotD(5, 10, "open");
        await session.PutSlotE(6, 10, "open");
        var claimed = await session.ClaimSlotA(7, 10, "held");
        var outside = await session.ClaimSlotA(8, 10, "closed");

        var rows = await harness.RowsAsync(
            $"SELECT id || ' ' || hits FROM {Table(provider, "slot")} ORDER BY id"
        );

        await Assert.That(claimed).IsNull();
        await Assert.That(outside).IsNotNull();
        await Assert.That(string.Join(", ", rows)).IsEqualTo("1 5, 8 0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_in_SQL_holds_only_the_rows_it_says(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var empty = await session.ClaimSlotCode(1, "");
        var emptyAgain = await session.ClaimSlotCode(2, "");
        var missing = await session.ClaimSlotCode(3, null);
        var coded = await session.ClaimSlotCode(4, "x");
        var repeated = await session.ClaimSlotCode(5, "x");

        await Assert.That(empty).IsNotNull();
        await Assert.That(emptyAgain).IsNotNull();
        await Assert.That(missing).IsNotNull();
        await Assert.That(coded).IsNotNull();
        await Assert.That(repeated).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignore_without_a_target_leaves_the_transaction_of_the_application_usable(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();

        await using (var session = caller.Session())
        {
            var first = await session.SignUpAnyway(1, "a@b.c");
            var repeated = await session.SignUpAnyway(2, "a@b.c");
            await caller.NoteAsync("after");
            var next = await session.SignUpAnyway(3, "d@e.f");

            await Assert.That(first).IsNotNull();
            await Assert.That(repeated).IsNull();
            await Assert.That(next).IsNotNull();
        }

        await caller.CommitAsync();

        var rows = await harness.RowsAsync(
            $"SELECT id FROM {Table(provider, "person")} ORDER BY id"
        );

        await Assert.That(string.Join(' ', rows)).IsEqualTo("1 3");
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(1);
    }

    private static string Table(string provider, string name) =>
        provider == "postgres" ? $"index_meetings.{name}" : $"\"index_meetings.{name}\"";
}
