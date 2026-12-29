using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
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

    private const string Created = """
        create module bins;
        module bins;
        create entity Bin { aisle: Int; level: Int; rules { primary(aisle, level); } }
        create entity Picker { id: Int @primary; aisle: Int; rules { unique(aisle, id); } }
        create entity Parcel {
          id: Int @primary;
          aisle: Int;
          bin: Bin by (aisle shared, level);
          picker: Picker? by (aisle shared, id);
        }
        """;

    private const string Filled = """
        module bins;
        alter entity Bin {
          add tags: Set<String>;
          add steps: List<String>;
          add marks: Bag<Int>;
          add prices: Map<String, Decimal>;
        }
        alter entity Parcel {
          add tags: Set<String>;
          add steps: List<String>;
          add marks: Bag<Int>;
          add prices: Map<String, Decimal>;
        }
        """;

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
                await session.ChangeBin(Low.Aisle, Low.Level, "n", "more", 9, "w", 4.50m);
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
        await using var database = await AppliedDatabase.CreateAsync();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(Created, Filled)
        );

        await Assert.That(applied.Refusal?.Message).IsNull();

        await using var factory = GoodbPostgres.CreateSessionFactory(database.ConnectionString);
        await using var session = await factory.OpenSessionAsync();
        await Seed(session);

        await Assert
            .That(Listed(Shown(await session.Bins().ToListAsync())))
            .IsEqualTo(Listed(Seeded));
    }

    [Test]
    public async Task A_database_that_has_the_columns_takes_the_migrations_as_applied()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);

        var baseline = await new MigrationRecorder(
            LanguageMigrations.Directory(Created, Filled),
            dataSource,
            "1"
        ).BaselineAsync(through: 2);

        await Assert.That(baseline.Refusal?.Message).IsNull();
        await Assert.That(baseline.Migrations).IsEquivalentTo(["0001_m1", "0002_m2"]);
        await Assert.That(baseline.Notes).IsEmpty();
    }

    private static string[] Shown(IReadOnlyList<Bin> bins) =>
        [
            .. bins.Select(x =>
                $"{x.Aisle}.{x.Level}:{Listed(x.Tags.Order())}:{Listed(x.Steps)}:{Listed(x.Marks.Order())}:{Priced(x.Prices)}"
            ),
        ];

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
