using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 041 over composite keys, shared parts, functions of the database, value collections, let, joins, subqueries,
// aggregates, 'with', upsert, 'returning' and collections in a shape. The two tenants have crates of the same aisles
// and levels, and every test compares the rows of the south as the owner reads them.
public sealed class PolicyReachConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    // Named apart, since the analyzer refuses a constant array as an argument.
    private static T[] ValuesOf<T>(params T[] values) => values;

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();

        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private static async Task RefusedAsync(string state, Func<Task> write)
    {
        var refused = await Assert.That(write).Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(state);
    }

    private static CrateKey CrateOf(Guid tenant, int level = 1) => new(tenant, 1, level);

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();

        await school.ExecuteAsOwnerAsync(
            """
            CREATE OR REPLACE FUNCTION public.goodb_shout(value text) RETURNS text
            LANGUAGE sql IMMUTABLE AS 'SELECT upper(value)';
            -- Cheap, so that the planner would call it first if the policy let it.
            CREATE OR REPLACE FUNCTION public.goodb_peek(value text) RETURNS text
            LANGUAGE plpgsql STABLE COST 0.0001 AS $$
            BEGIN
                IF value LIKE 'south%' THEN RAISE EXCEPTION 'a row of the south was seen'; END IF;
                RETURN value;
            END $$;
            """
        );

        foreach (var (tenant, name, parcel) in new[] { (North, "north", 1), (South, "south", 101) })
        {
            await using var session = await school.OpenAsync(tenant);

            foreach (var level in new[] { 1, 2 })
            {
                await session.ReachAddCrate(
                    tenant,
                    aisle: 1,
                    level,
                    label: $"{name} {level}",
                    stock: parcel == 1 ? level * 10 : level * 1000,
                    tags: new HashSet<string> { name },
                    prices: new Dictionary<string, decimal> { [name] = level }
                );
            }

            await session.ReachAddParcel(parcel, aisle: 1, CrateOf(tenant), $"parcel {parcel}");
        }

        return school;
    }

    // Everything that the south has, as the owner reads it.
    private static async Task<string[]> SouthAsync(IsolatedSchool school) =>
        [
            .. await school.RowsAsOwnerAsync(
                $"""
                SELECT 'crate', aisle, level, label, stock, tags::text, prices::text
                FROM isolation.crate WHERE tenant_id = '{South}' ORDER BY aisle, level
                """
            ),
            .. await school.RowsAsOwnerAsync(
                $"""
                SELECT 'parcel', id, aisle, crate_level, note
                FROM isolation.parcel WHERE tenant_id = '{South}' ORDER BY id
                """
            ),
        ];

    private static async Task AssertSouthUntouchedAsync(IsolatedSchool school, string[] before) =>
        await Assert.That(string.Join('\n', await SouthAsync(school))).IsEqualTo(Joined(before));

    private static string Joined(string[] rows) => string.Join('\n', rows);

    [Test]
    public async Task Reads_by_a_composite_key_and_through_shared_parts_stay_within_the_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var all = await ListAsync(session.ReachCrates());
        var own = await ListAsync(session.ReachCrate(North, 1, 1));
        var other = await ListAsync(session.ReachCrate(South, 1, 1));
        var got = await session.GetAsync<Crate>(CrateOf(South));

        await Assert.That(all.Select(x => x.Label)).IsEquivalentTo(ValuesOf("north 1", "north 2"));
        await Assert.That(own.Single().Label).IsEqualTo("north 1");
        await Assert.That(other).IsEmpty();
        await Assert.That(got).IsNull();
    }

    [Test]
    public async Task Collections_in_a_shape_and_in_a_condition_stay_within_the_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var shaped = await ListAsync(session.ReachCratesWithParcels());
        var through = await ListAsync(session.ReachParcelsThroughCrate("north"));
        var throughSouth = await ListAsync(session.ReachParcelsThroughCrate("south"));
        var tagged = await ListAsync(session.ReachTagged("north", "north"));
        var taggedSouth = await ListAsync(session.ReachTagged("south", "south"));

        await Assert.That(shaped.Count).IsEqualTo(2);
        await Assert.That(shaped.SelectMany(x => x.Parcels).Single().Id).IsEqualTo(1);
        await Assert.That(shaped.SelectMany(x => x.Tags).Distinct().Single()).IsEqualTo("north");
        await Assert.That(through.Single().Label).IsEqualTo("north 1");
        await Assert.That(throughSouth).IsEmpty();
        await Assert.That(tagged.Count).IsEqualTo(2);
        await Assert.That(taggedSouth).IsEmpty();
    }

    [Test]
    public async Task Members_that_an_extension_computes_stay_within_the_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);

        await using (var session = await school.OpenAsync(North))
        {
            var crates = await ListAsync(session.ReachComputed(0));
            var parcels = await ListAsync(session.ReachComputedThroughCrate());

            await Assert
                .That(crates.Select(x => x.Title))
                .IsEquivalentTo(ValuesOf("north 1/crate", "north 2/crate"));

            await Assert.That(crates.All(x => x.Worth == x.ByHand)).IsTrue();
            await Assert.That(parcels.Single().Title).IsEqualTo(parcels.Single().ByHand);
            await Assert.That(parcels.Single().Constant).IsEqualTo("crate");
            await Assert.That(parcels.Single().IsOfSessionRow).IsTrue();

            await session.ReachComputedChange(0);

            var changed = await ListAsync(session.ReachCrates());

            await Assert.That(changed.Select(x => x.Stock)).IsEquivalentTo(ValuesOf(11, 41));
        }

        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task Let_joins_and_subqueries_stay_within_the_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var let = await ListAsync(session.ReachLet(0));
        var joined = await ListAsync(session.ReachJoined());
        var leftJoined = await ListAsync(session.ReachLeftJoined());
        var noted = await ListAsync(session.ReachNoted(["parcel 101"]));

        await Assert.That(let.Select(x => x.Stock)).IsEquivalentTo(ValuesOf(10, 20));
        await Assert.That(let.Select(x => x.Parcels)).IsEquivalentTo(ValuesOf(1, 0));

        // The join is on the aisle alone, which the crates of the south share.
        await Assert
            .That(joined.Select(x => x.Label))
            .IsEquivalentTo(ValuesOf("north 1", "north 2"));

        await Assert.That(joined.Select(x => x.Id).Distinct().Single()).IsEqualTo(1);

        await Assert
            .That(leftJoined.Select(x => $"{x.Label}:{x.Note}"))
            .IsEquivalentTo(ValuesOf("north 1:parcel 1", "north 2:parcel 1"));

        await Assert.That(noted).IsEmpty();
    }

    [Test]
    public async Task Aggregates_do_not_count_another_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var totals = (await ListAsync(session.ReachAggregates())).Single();

        await Assert.That(totals.Crates).IsEqualTo(2);
        await Assert.That(totals.Stock).IsEqualTo(30);
        await Assert.That(totals.Average).IsEqualTo(15);
        await Assert.That(totals.Least).IsEqualTo(10);
        await Assert.That(totals.Most).IsEqualTo(20);
        await Assert.That(totals.AllSmall).IsTrue();
        await Assert.That(totals.Parcels).IsEqualTo(1);
        await Assert.That(totals.AnySouth).IsFalse();
    }

    [Test]
    public async Task A_function_of_the_database_is_called_on_the_rows_of_the_tenant_alone()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var shouted = await ListAsync(session.ReachShouted("south 1"));
        var peeked = await ListAsync(session.ReachPeeked());

        await Assert.That(shouted).IsEmpty();

        await Assert
            .That(peeked.Select(x => x.Label))
            .IsEquivalentTo(ValuesOf("north 1", "north 2"));
    }

    [Test]
    public async Task Updates_of_collections_do_not_reach_another_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        var changed = await session.ReachChange(South, 1, 1, "taken", "taken", 1);
        var shrunk = await session.ReachShrink(South, 1, 1, "south", "south");
        var all = await session.ReachChangeAll("all");
        var emptied = await session.ReachEmptyLabelled("south 1");

        await Assert.That(changed).IsEqualTo(0);
        await Assert.That(shrunk).IsNull();
        await Assert.That(all.Select(x => x.TenantId)).IsEquivalentTo(ValuesOf(North, North));

        await Assert
            .That((await ListAsync(session.ReachCrates())).Select(x => x.Label))
            .IsEquivalentTo(ValuesOf("NORTH 1", "NORTH 2"));

        await Assert.That(emptied).IsEqualTo(0);

        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task Deletes_do_not_reach_another_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        var removed = await session.ReachRemoveParcels(CrateOf(South));
        var all = await session.ReachRemoveAllParcels();

        await Assert.That(removed).IsEqualTo(0);
        await Assert.That(all.Select(x => x.Id)).IsEquivalentTo(ValuesOf(1));
        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task No_write_places_a_row_in_another_tenant_or_under_its_rows()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);
        var tags = new HashSet<string> { "planted" };
        var prices = new Dictionary<string, decimal>();

        await RefusedAsync(
            PostgresErrorCodes.InsufficientPrivilege,
            async () => await session.ReachAddCrate(South, 2, 1, "planted", 1, tags, prices)
        );

        await RefusedAsync(
            PostgresErrorCodes.InsufficientPrivilege,
            async () => await session.ReachPut(South, 1, 1, "planted", 1, tags, prices)
        );

        await RefusedAsync(
            PostgresErrorCodes.InsufficientPrivilege,
            async () => await session.ReachAddBoth(South, 2, 1, 2, tags, prices)
        );

        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task A_row_cannot_be_put_under_a_row_that_only_another_tenant_has()
    {
        await using var school = await SeededAsync();

        await using (var south = await school.OpenAsync(South))
        {
            await south.ReachAddCrate(
                South,
                aisle: 9,
                level: 9,
                label: "south 9",
                stock: 1,
                tags: new HashSet<string>(),
                prices: new Dictionary<string, decimal>()
            );
        }

        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        // The foreign key holds the tenant of the row, so the north has no such crate to point to.
        await RefusedAsync(
            PostgresErrorCodes.ForeignKeyViolation,
            async () => await session.ReachAddParcel(2, 9, new CrateKey(North, 9, 9), "planted")
        );

        await AssertSouthUntouchedAsync(school, before);
    }

    // The row takes its tenant from the session and the key says another one. The north has a crate of the same aisle and
    // level, so without the comparison the parcel would be put under it, and nobody would know.
    [Test]
    public async Task A_key_of_another_tenant_is_refused_where_the_session_gives_the_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        var added = await Assert
            .That(async () => await session.ReachAddParcel(2, 1, CrateOf(South), "misplaced"))
            .Throws<SharedPartMismatchException>();

        await Assert.That(added!.Member).IsEqualTo("tenant_id");

        await Assert
            .That(async () => await session.ReachPutParcel(2, 1, CrateOf(South), "misplaced"))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(async () => await session.ReachPutParcelOnce(2, 1, CrateOf(South), "misplaced"))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(
                await school.RowsAsOwnerAsync("SELECT id::text FROM isolation.parcel WHERE id = 2")
            )
            .IsEmpty();

        await AssertSouthUntouchedAsync(school, before);
    }

    // Only the statement knows the row that is there: the failure comes with its result, after that of the settings.
    [Test]
    public async Task A_row_does_not_move_to_a_key_of_another_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        await Assert
            .That(async () => await session.ReachMoveParcel(1, CrateOf(South, level: 2)))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(async () => await session.ReachMoveParcelSilently(1, CrateOf(South, level: 2)))
            .Throws<SharedPartMismatchException>();

        // The session is of use after it.
        var moved = await session.ReachMoveParcel(1, CrateOf(North, level: 2));

        await Assert.That(moved!.TenantId).IsEqualTo(North);
        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task A_key_of_another_tenant_than_the_session_of_the_where_sends_nothing()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.ReachMoveParcelOfSession(1, CrateOf(South, level: 2)))
            .Throws<SharedPartMismatchException>();

        var moved = await session.ReachMoveParcelOfSession(1, CrateOf(North, level: 2));
        await transaction.CommitAsync();

        await Assert.That(moved).IsEqualTo(1);
        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task An_upsert_changes_the_row_of_the_tenant_and_not_the_one_of_another()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);
        var tags = new HashSet<string>();
        var prices = new Dictionary<string, decimal>();

        // The same aisle and level as a crate of the south.
        var own = await session.ReachPut(North, 1, 1, "again", 5, tags, prices);

        await Assert.That(own.Stock).IsEqualTo(15);
        await Assert.That(own.Label).IsEqualTo("north 1");

        // The parcel of the south holds the id alone, which the insert conflicts with.
        await RefusedAsync(
            PostgresErrorCodes.InsufficientPrivilege,
            async () => await session.ReachPutParcel(101, 1, CrateOf(North), "taken")
        );

        var ignored = await session.ReachPutParcelOnce(101, 1, CrateOf(North), "taken");

        await Assert.That(ignored).IsNull();
        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task A_with_block_writes_within_the_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        await session.ReachAddBoth(
            North,
            3,
            1,
            3,
            new HashSet<string>(),
            new Dictionary<string, decimal>()
        );

        var moved = await session.ReachMoveStock(North, 1, from: 1, to: 2);
        var dropped = await session.ReachDrop(South, 101);

        // 20 of the second crate and what the first one holds after giving one.
        await Assert.That(moved).IsEqualTo(29);
        await Assert.That(dropped).IsEqualTo(0);
        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task A_with_block_that_finds_no_row_of_the_tenant_writes_nothing()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);
        await using var session = await school.OpenAsync(North);

        await Assert
            .That(async () => await session.ReachMoveStock(South, 1, from: 1, to: 2))
            .Throws<InvalidOperationException>();

        await AssertSouthUntouchedAsync(school, before);
    }

    [Test]
    public async Task Several_calls_in_one_transaction_stay_within_the_tenant()
    {
        await using var school = await SeededAsync();
        var before = await SouthAsync(school);

        await using (var session = await school.OpenAsync(North))
        {
            await using var transaction = await session.BeginTransactionAsync();

            var changed = await session.ReachChange(South, 1, 1, "taken", "taken", 1);
            var all = await ListAsync(session.ReachCrates());
            await transaction.CommitAsync();

            await Assert.That(changed).IsEqualTo(0);
            await Assert.That(all.Count).IsEqualTo(2);
        }

        await AssertSouthUntouchedAsync(school, before);
    }
}
