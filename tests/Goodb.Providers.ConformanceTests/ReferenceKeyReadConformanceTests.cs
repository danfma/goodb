using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Larder;
using Goodb.Providers.ConformanceTests.Schema.Pantry;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The key of a reference is read from the row that refers, so it is what the row holds, with or without the row that
/// it points at.
/// </summary>
public sealed class ReferenceKeyReadConformanceTests
{
    [Test]
    public async Task The_key_of_a_reference_filters_orders_and_is_selected()
    {
        await Expect(
            async session =>
                [
                    Listed((await session.PantryLinesOf(1).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.PantryLinesOfSession().ToListAsync()).Select(x => x.Id)),
                    .. (await session.PantryLinesBySpare().ToListAsync()).Select(x =>
                        $"{x.Id} {x.Buffet} {Written(x.Spare)}"
                    ),
                    Listed(
                        (await session.PantryLinesWithoutSpare().ToListAsync()).Select(x => x.Id)
                    ),
                    Listed((await session.PantryLinesLet().ToListAsync()).Select(x => x.Id)),
                    .. (await session.PantryLineShapes().ToListAsync()).Select(x =>
                        $"{x.Id} {x.Buffet.Id} {Written(x.Spare?.Id)}"
                    ),
                    .. (await session.PantryLineFigures().ToListAsync()).Select(x =>
                        $"{x.Least} {x.Most} {x.InFirst}"
                    ),
                    .. (await session.PantryJars(1).ToListAsync()).Select(x =>
                        $"{x.Id} {x.Shelf.Buffet.Id}.{x.Shelf.Number} {Written(x.Spare?.Number)}"
                    ),
                ],
            "10,12",
            "10,12",
            // NULL where it comes on each database alike.
            "11 2 -",
            "12 1 1",
            "10 1 2",
            "10,11",
            "10,12,11",
            "10 1 2",
            "11 2 -",
            "12 1 1",
            "1 2 2",
            "20 1.1 -",
            "21 1.2 1"
        );
    }

    [Test]
    public async Task A_missing_reference_that_shares_a_column_has_no_key()
    {
        await Expect(
            async session =>
            {
                await session.PantryAddTin(30, buffet: 1, shelf: new ShelfKey(1, 2));
                await session.PantryAddTin(31, buffet: 1, shelf: null);

                return
                [
                    .. (await session.PantryTins().ToListAsync()).Select(x =>
                        $"{x.Id} {Written(x.Shelf?.Buffet.Id)} {Written(x.Shelf?.Number)}"
                    ),
                    .. (await session.PantryTinKeys().ToListAsync()).Select(x =>
                        $"{x.Id} {Written(x.Buffet)} {Written(x.Number)}"
                    ),
                    Listed((await session.PantryTinsIn(1).ToListAsync()).Select(x => x.Id)),
                ];
            },
            "30 1 2",
            "31 - -",
            "30 1 2",
            "31 - -",
            "30"
        );
    }

    [Test]
    public async Task A_write_filters_by_the_key_of_a_reference()
    {
        await Expect(
            async session =>
            {
                var served = await session.PantryServe(2);
                var returned = await session.PantryServeSession(10);
                var elsewhere = await session.PantryServeSession(11);
                var removed = await session.PantryClear(2);
                var left = await session.PantryLinesBySpare().ToListAsync();

                return
                [
                    $"{served}",
                    $"{returned?.Servings} {elsewhere is null}",
                    $"{removed}",
                    Listed(left.Select(x => x.Id)),
                ];
            },
            "1",
            "10 True",
            "1",
            "11,12"
        );
    }

    // A database that was taken over may lack the foreign key (027), and a row of it may point at none.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_that_points_at_no_row_keeps_its_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(BuffetOne);
        await SeedAsync(session);
        await OrphanAsync(harness, provider);

        var byKey = await session.PantryLinesOf(99).ToListAsync();
        var shaped = await session.PantryLineShapes().ToListAsync();
        var named = await session.PantryLineNames().ToListAsync();

        await Assert.That(Listed(byKey.Select(x => x.Id))).IsEqualTo("13");
        await Assert.That(shaped.Single(x => x.Id == 13).Buffet.Id).IsEqualTo(99);

        // A member that is not in the row is read from the target, without which there is no row.
        await Assert.That(Listed(named.Select(x => x.Id))).IsEqualTo("10,11,12");
    }

    [Test]
    public async Task A_row_that_a_policy_hides_leaves_its_key_in_the_row_that_refers()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var owner = await school.Sessions.OpenSessionAsync(Crock(1)))
        {
            await owner.LarderAddCrock(1, "one");
            await owner.LarderAddLabel(10, 1);
        }

        await using (var other = await school.Sessions.OpenSessionAsync(Crock(2)))
        {
            await other.LarderAddCrock(2, "two");
            await other.LarderAddLabel(11, 2);
        }

        await using var session = await school.Sessions.OpenSessionAsync(Crock(1));

        var own = await session.LarderLabelsOfSession().ToListAsync();
        var keys = await session.LarderLabelKeys().ToListAsync();
        var names = await session.LarderLabelNames().ToListAsync();

        await Assert.That(Listed(own.Select(x => x.Id))).IsEqualTo("10");
        await Assert.That(Listed(keys.Select(x => x.Crock.Id))).IsEqualTo("1,2");
        await Assert.That(Listed(names.Select(x => x.Crock.Name))).IsEqualTo("one");
    }

    private static PantrySessionValues BuffetOne => new() { BuffetId = 1 };

    private static LarderSessionValues Crock(int id) => new() { CrockId = id };

    private static async Task Expect(
        Func<ISession, Task<IReadOnlyList<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync(BuffetOne);
            await SeedAsync(session);

            return await scenario(session);
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static async Task SeedAsync(ISession session)
    {
        await session.PantryAddBuffet(1, "first");
        await session.PantryAddBuffet(2, "second");
        await session.PantryAddLine(10, buffet: 1, spare: 2, servings: 0);
        await session.PantryAddLine(11, buffet: 2, spare: null, servings: 0);
        await session.PantryAddLine(12, buffet: 1, spare: 1, servings: 0);
        await session.PantryAddShelf(1, 1, "low");
        await session.PantryAddShelf(1, 2, "high");
        await session.PantryAddJar(20, new ShelfKey(1, 1), spare: null);
        await session.PantryAddJar(21, new ShelfKey(1, 2), spare: new ShelfKey(1, 1));
    }

    // Line 13 points at buffet 99, which there is not, as another tool could leave it without the foreign key.
    private static async Task OrphanAsync(ProviderHarness harness, string provider)
    {
        if (provider == "postgres")
        {
            await harness.ExecuteAsync(
                """
                ALTER TABLE pantry.line DROP CONSTRAINT line_buffet_id_fkey;
                INSERT INTO pantry.line (id, buffet_id, servings) VALUES (13, 99, 0);
                """
            );

            return;
        }

        await using var connection = new SqliteConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText = """
            PRAGMA foreign_keys = OFF;
            INSERT INTO "pantry.line" (id, buffet_id, servings) VALUES (13, 99, 0);
            """;

        await command.ExecuteNonQueryAsync();
    }

    private static string Written(int? value) =>
        value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    private static string Listed<T>(IEnumerable<T> values) => string.Join(',', values);
}
