using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Joining;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A <c>join</c> that follows a reference or a collection (120), on every provider.</summary>
public sealed class JoinByPathConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_is_joined_once_and_read_by_both_names(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(Text(await session.WorksOf("Ada")))
            .IsEqualTo("1 Ada Ada North|3 Ada Ada North");

        await Assert.That(Text(await session.WorksWithBackup())).IsEqualTo("1 Bea Bea|2 Ada Ada");

        await Assert
            .That(Text(await session.WorksAndBackup()))
            .IsEqualTo("1 Bea Bea South|2 Ada Ada North|3 - - -");

        await Assert
            .That(
                string.Join(
                    "|",
                    (await session.WorksShaped()).Select(x =>
                        $"{x.Id} {x.Owner.Name} {x.Owner.Firm.Name} {x.Backup?.Name ?? "-"} {x.Backup?.Firm.Name ?? "-"}"
                    )
                )
            )
            .IsEqualTo("1 Ada North Bea South|2 Bea South Ada North|3 Ada North - -");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_a_left_join_leaves_out_the_path_still_reads(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(Text(await session.WorksAndFiltered("Ada")))
            .IsEqualTo("1 Ada Ada - Bea|2 - Bea Ada Ada|3 Ada Ada - -");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_two_columns_and_a_collection_are_joined_whole(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(Text(await session.WorksAtBench())).IsEqualTo("1 one-five|2 two-five");

        await Assert.That(Text(await session.WorksAndParts(5))).IsEqualTo("1 11|1 12|2 -|3 -");

        await Assert.That(Text(await session.WorksOfFirm(1))).IsEqualTo("1 North|3 North");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_goes_with_one_group_pick_a_page_and_several_queries(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.OneWork(2)).IsEqualTo(new OneWorkResult("second", "Bea"));

        await Assert.That(await session.OneWork(9)).IsNull();
        await Assert.That(Text(await session.WorksByOwner())).IsEqualTo("Ada 2|Bea 1");

        await Assert
            .That(
                string.Join(
                    "|",
                    (await session.GreatestPartOfEach())
                        .OrderBy(x => x.Id)
                        .Select(x => $"{x.Id} {x.Part} {x.Owner}")
                )
            )
            .IsEqualTo("1 12 Ada|2 20 Bea");

        await Assert.That(Text(await session.AfterAPage())).IsEqualTo("1 Ada North|2 Bea South");

        await Assert.That(Text(await session.BeforeAPage())).IsEqualTo("1 North|2 South");
        await Assert.That(Text(await session.OwnersOfWorks())).IsEqualTo("1 Ada|2 Bea");

        await Assert
            .That(Text(await session.OwnersAndBackups()))
            .IsEqualTo("1 Ada|1 Bea|2 Ada|2 Bea|3 Ada");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_in_parentheses_follows_a_row_around_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var rows = await session.WorksOfOwners();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Id} {string.Join(",", x.Firms)} {string.Join(",", x.Backups.Select(y => $"{y.Id} {y.Name} {y.Firm}"))}"
                    )
                )
            )
            .IsEqualTo("1 North,North 1 Bea South|2 South 2 Ada North");
    }

    // What a policy hides, and a row that another tool took away, are missing in the same way.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_stays_where_what_its_optional_path_leads_to_is_missing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await TakeAwaySouthAsync(harness, provider);

        await Assert.That(Text(await session.FirmOfTheBackup())).IsEqualTo("1 Bea -|2 Ada North");

        await Assert
            .That(
                string.Join(
                    "|",
                    (await session.FirmInAShape()).Select(x =>
                        $"{x.Id} {x.Backup!.Name} {x.Backup.Firm.Staff.Count}"
                    )
                )
            )
            .IsEqualTo("1 Bea 0|2 Ada 1");

        await Assert.That(Text(await session.StaffOfTheFirm())).IsEqualTo("1 0|2 1");
    }

    // The row that is there asks for its firm, so the order in which the two are read says nothing.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_path_and_the_row_give_the_same_in_either_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(Text(await session.FirmByThePathAndByTheRow()))
            .IsEqualTo("1 South South|2 North North");

        await TakeAwaySouthAsync(harness, provider);

        await Assert
            .That(Text(await session.FirmByThePathAndByTheRow()))
            .IsEqualTo("2 North North");

        await Assert
            .That(Text(await session.FirmByTheRowAndByThePath()))
            .IsEqualTo("2 North North");

        await Assert
            .That(Text(await session.FirmJoinedByThePathAndReadByTheRow()))
            .IsEqualTo("2 North North");

        await Assert.That(Text(await session.StaffByThePathAndByTheRow())).IsEqualTo("2 1 1");

        await Assert.That(Text(await session.StaffByTheRowAndByThePath())).IsEqualTo("2 1 1");
    }

    private static Task TakeAwaySouthAsync(ProviderHarness harness, string provider) =>
        harness.ExecuteAsync(
            provider == "postgres"
                ? "SET session_replication_role = replica; DELETE FROM joining.firm WHERE id = 2"
                : "PRAGMA foreign_keys = OFF; DELETE FROM \"joining.firm\" WHERE id = 2"
        );

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await session.AddFirm(1, "North");
        await session.AddFirm(2, "South");
        await session.AddOwner(1, "Ada", 1);
        await session.AddOwner(2, "Bea", 2);
        await session.AddBench(1, 5, "one-five");
        await session.AddBench(2, 5, "two-five");
        await session.AddWork(1, "first", owner: 1, backup: 2, room: 1, number: 5);
        await session.AddWork(2, "second", owner: 2, backup: 1, room: 2, number: 5);
        await session.AddWork(3, "third", owner: 1, backup: null, room: 1, number: null);
        await session.AddPart(10, 1, 1);
        await session.AddPart(11, 1, 5);
        await session.AddPart(12, 1, 8);
        await session.AddPart(20, 2, 2);

        return session;
    }

    // The members of each row in the order they are selected, and '-' for one that is missing.
    private static string Text<T>(System.Collections.Generic.IReadOnlyList<T> rows)
        where T : notnull => string.Join("|", rows.Select(TextOf));

    private static string TextOf<T>(T row)
        where T : notnull
    {
        var members = row.ToString()!.Split('{', 2)[1].TrimEnd('}', ' ').Split(", ");

        return string.Join(
            " ",
            members.Select(x => x.Split(" = ") is [_, { Length: > 0 } value] ? value.Trim() : "-")
        );
    }
}
