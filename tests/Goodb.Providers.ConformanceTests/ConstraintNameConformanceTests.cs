using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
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
        var first =
            "create module app; create "
            + $"@check(code >= 0, name: \"{Minimum}\") "
            + $"entity Member {{ id: Int @primary; code: Int @unique(name: \"{Unique}\"); }}";

        var second =
            "alter entity Member { alter code: Int @unique(name: \"member_code_key\"); "
            + $"remove @check(name: \"{Minimum}\"); add @check(code >= 0, name: \"member_code_min\"); }}";

        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            AppliedDatabase.ToolVersion
        );

        var created = await applier.ApplyAsync(LanguageMigrations.Directory(first));
        var cut = await database.RowsAsync(Constraints);
        var renamed = await applier.ApplyAsync(LanguageMigrations.Directory(first, second));

        await Assert.That(created.Refusal?.Message).IsNull();
        await Assert.That(renamed.Refusal?.Message).IsNull();

        // The same constraints, by their object ids, under the new names.
        await Assert
            .That(Ids(await database.RowsAsync(Constraints), "member_code_key", "member_code_min"))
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
