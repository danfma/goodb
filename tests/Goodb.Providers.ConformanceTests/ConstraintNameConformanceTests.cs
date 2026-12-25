using Goodb.Abstractions.Migrations;
using Goodb.Providers.ConformanceTests.Schema.Longnames;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Constraint names longer than the 63 bytes PostgreSQL keeps.</summary>
public sealed class ConstraintNameConformanceTests
{
    private const string Table = "membership_invitation_approval_history_entry_table";

    // Longer than 63 bytes, as the generator once named constraints.
    private const string Unique = "unique_" + Table + "_code_key";
    private const string Minimum = "least_of_" + Table + "_code_min";

    private const string Constraints =
        "SELECT conname || ' ' || oid::text FROM pg_constraint WHERE conrelid = 'app.member'::regclass "
        + "AND contype IN ('u', 'c') ORDER BY 1";

    [Test]
    public async Task Names_alike_for_63_bytes_stay_apart()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddRevocation(1, 1, 1);

            return
            [
                await Outcome(async () => await session.AddRevocation(2, 1, 2)),
                await Outcome(async () => await session.AddRevocation(3, 3, 1)),
                await Outcome(async () => await session.AddRevocation(4, -1, 4)),
                await Outcome(async () => await session.AddRevocation(5, 5, -1)),
                await Outcome(async () => await session.AddRevocation(6, 6, 6)),
            ];
        });

        var expected = new[] { "refused", "refused", "refused", "refused", "accepted" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_composite_key_of_a_table_with_a_long_name_is_created_and_holds()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddRecord(1, 1);

            return
            [
                await Outcome(async () => await session.AddRecord(1, 1)),
                await Outcome(async () => await session.AddRecord(1, 2)),
            ];
        });

        var expected = new[] { "refused", "accepted" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_key_of_a_table_with_the_longest_name_is_created_and_holds()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddLongest(1);

            return
            [
                await Outcome(async () => await session.AddLongest(1)),
                await Outcome(async () => await session.AddLongest(2)),
            ];
        });

        var expected = new[] { "refused", "accepted" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_constraint_under_its_cut_name_is_renamed_rather_than_created_again()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members(Unique, Minimum));
        await database.ApplyAsync();
        var cut = await database.QueryAsync(Constraints);

        var captured = database.Capture(Members("member_code_key", "member_code_min"));
        var result = await database.ApplyAsync();

        await Assert.That(captured.Migration!.IsDestructive).IsFalse();
        await Assert.That(result.Refusal).IsNull();

        // The same constraints, by their object ids, under the new names.
        await Assert
            .That(Ids(await database.QueryAsync(Constraints), "member_code_key", "member_code_min"))
            .IsEquivalentTo(Ids(cut, Unique[..63], Minimum[..63]));
    }

    private static List<string> Ids(List<string> constraints, params string[] names) =>
        [
            .. names.Select(name =>
                constraints
                    .Single(x => x.StartsWith(name + " ", StringComparison.Ordinal))
                    .Split(' ')[1]
            ),
        ];

    private static SchemaSnapshot Members(string unique, string minimum) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [new("id", "Int", true, true, null), new("code", "Int", true, false, null)],
                    [
                        new(ConstraintSnapshotKind.Unique, unique, ["code"], null),
                        new(ConstraintSnapshotKind.Check, minimum, ["code"], "\"code\" >= 0"),
                    ]
                ),
            ]
        );

    private static async Task<string> Outcome(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
