using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Bins;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Collections of values (037) of an owner with a composite key, and of one that shares a part of it (040). The bins
/// share one part of their keys, so that a statement that leaves a part out reads or writes another bin.
/// </summary>
public sealed class CompositeKeyCollectionConformanceTests
{
    private static readonly BinKey Low = new(1, 1);
    private static readonly BinKey High = new(1, 2);
    private static readonly BinKey Far = new(2, 1);

    private static readonly string[] Seeded =
    [
        "1.1:a:one:1:x=1.50",
        "1.2:b:two:2:y=2.50",
        "2.1:c:three:3:z=3.50",
    ];

    [Test]
    public async Task The_collections_of_each_row_are_its_own()
    {
        await Expect(async session => Shown(await session.Bins().ToListAsync()), Seeded);
    }

    [Test]
    public async Task A_change_of_the_collections_takes_every_part_of_the_key()
    {
        await Expect(
            async session =>
            {
                await session.ChangeBin(Low, "n", "more", 9, "w", 4.50m);
                await session.ChangeParcel(High, "n", "more", 9, "w", 4.50m);

                var bins = await session.BinsWithParcels().ToListAsync();

                return
                [
                    .. bins.Select(x =>
                        $"{x.Aisle}.{x.Level}:{Listed(x.Tags.Order())}:{Priced(x.Prices)}|"
                        + Listed(
                            x.Parcels.Select(p =>
                                $"{p.Id}:{Listed(p.Tags.Order())}:{Listed(p.Steps)}:{Listed(p.Marks.Order())}:{Priced(p.Prices)}"
                            )
                        )
                    ),
                ];
            },
            "1.1:a,n:w=4.50,x=1.50|1:a:one:1:x=1.50",
            "1.2:b:y=2.50|2:b,n:two,more:2,9:w=4.50,y=2.50",
            "2.1:c:z=3.50|3:c:three:3:z=3.50"
        );
    }

    [Test]
    public async Task A_removal_is_returned_with_the_row_that_it_left()
    {
        await Expect(
            async session =>
            {
                await session.ShrinkParcel(High, "b", "two", 2, "y");

                return
                [
                    .. (await session.BinsWithParcels().ToListAsync())
                        .SelectMany(x => x.Parcels)
                        .Select(p =>
                            $"{p.Id}:{p.Tags.Count}:{p.Steps.Count}:{p.Marks.Count}:{p.Prices.Count}"
                        ),
                ];
            },
            "1:1:1:1:1",
            "2:0:0:0:0",
            "3:1:1:1:1"
        );
    }

    [Test]
    public async Task A_search_and_a_navigation_reach_the_row_of_the_whole_key()
    {
        await Expect(
            async session =>
            {
                var tagged = await session.BinsTagged("b", "y").ToListAsync();
                var through = await session.ParcelsThroughBin("b").ToListAsync();

                return
                [
                    Listed(tagged.Select(x => $"{x.Aisle}.{x.Level}")),
                    Listed(
                        through.Select(x =>
                            $"{x.Id}:{Listed(x.Tags)}:{Listed(x.Steps)}:{Listed(x.Marks)}:{Priced(x.Prices)}"
                        )
                    ),
                ];
            },
            "1.2",
            "2:b:two:2:y=2.50"
        );
    }

    [Test]
    public async Task The_migrations_of_both_entities_serve_their_statements()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        using var directory = new TemporaryDirectory();
        var bins = Bins();
        MigrationRunner.Create(Without(bins), directory.Path, "init");
        var added = MigrationRunner.Create(bins, directory.Path, "collections");

        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        var applied = await MigrationRunner.ApplyAsync(dataSource, directory.Path);

        await Assert.That(added.Unsupported.Count).IsEqualTo(0);
        await Assert.That(applied.Refusal).IsNull();

        await using var session = await harness.Factory.OpenSessionAsync();
        await Seed(session);

        await Assert
            .That(Listed(Shown(await session.Bins().ToListAsync())))
            .IsEqualTo(Listed(Seeded));
    }

    [Test]
    public async Task A_database_that_has_the_columns_takes_the_first_migration_as_applied()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        using var directory = new TemporaryDirectory();
        MigrationRunner.Create(Bins(), directory.Path, "init");

        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        var result = await MigrationRunner.BaselineAsync(dataSource, directory.Path);

        await Assert.That(result.Refusal).IsNull();
        await Assert.That(result.ConstraintsNotFound.Count).IsEqualTo(0);
    }

    private static string[] Shown(IReadOnlyList<Bin> bins) =>
        [
            .. bins.Select(x =>
                $"{x.Aisle}.{x.Level}:{Listed(x.Tags.Order())}:{Listed(x.Steps)}:{Listed(x.Marks.Order())}:{Priced(x.Prices)}"
            ),
        ];

    private static SchemaSnapshot Bins()
    {
        var all = SchemaSnapshotRegistry.Current!;

        return all with
        {
            Schemas = ["bins"],
            Tables = [.. all.Tables.Where(x => x.Schema == "bins")],
        };
    }

    private static SchemaSnapshot Without(SchemaSnapshot snapshot) =>
        snapshot with
        {
            Tables =
            [
                .. snapshot.Tables.Select(table =>
                    table with
                    {
                        Columns =
                        [
                            .. table.Columns.Where(x =>
                                x.Name is not ("tags" or "steps" or "marks" or "prices")
                            ),
                        ],
                    }
                ),
            ],
        };

    private static async Task Expect(Func<ISession, Task<string[]>> read, params string[] expected)
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            return await read(session);
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo(string.Join("|", expected));
        await Assert.That(string.Join("|", sqlite)).IsEqualTo(string.Join("|", expected));
    }

    private static async Task Seed(ISession session)
    {
        var bins = new (BinKey Key, string Tag, string Step, int Mark, string Name, decimal Price)[]
        {
            (Low, "a", "one", 1, "x", 1.50m),
            (High, "b", "two", 2, "y", 2.50m),
            (Far, "c", "three", 3, "z", 3.50m),
        };

        foreach (var (index, bin) in bins.Index())
        {
            var prices = new Dictionary<string, decimal> { [bin.Name] = bin.Price };

            await session.AddBin(
                bin.Key.Aisle,
                bin.Key.Level,
                new HashSet<string> { bin.Tag },
                [bin.Step],
                [bin.Mark],
                prices
            );

            await session.AddParcel(
                index + 1,
                bin.Key.Aisle,
                bin.Key,
                new HashSet<string> { bin.Tag },
                [bin.Step],
                [bin.Mark],
                prices
            );
        }
    }

    private static string Listed<T>(IEnumerable<T> values) => string.Join(",", values);

    private static string Priced(IReadOnlyDictionary<string, decimal> prices) =>
        Listed(
            prices
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => FormattableString.Invariant($"{x.Key}={x.Value:0.00}"))
        );

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } =
            System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "goodb_bins_" + Guid.NewGuid().ToString("N")
            );

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Path))
            {
                System.IO.Directory.Delete(Path, recursive: true);
            }
        }
    }
}
