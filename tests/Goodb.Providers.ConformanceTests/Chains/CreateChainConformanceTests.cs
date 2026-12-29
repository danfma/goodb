using System.Collections.Concurrent;
using Goodb.Migrations.Tests.Authoring;
using Npgsql;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>
/// Chains of <c>create</c> and <c>apply</c> over tables with rows: whatever applies loses no row and no value that no
/// <c>drop</c> names, and ends in the catalogue of a database made from the schema.
/// </summary>
// Hundreds of databases at once: beside the rest of the suite, the tests that read the log of their server timed out.
[NotInParallel]
public sealed class CreateChainConformanceTests
{
    private const int Chains = 400;
    private const int Seed = 20_261_225;
    private const int Length = 5;

    [Test]
    public async Task Random_chains_apply_over_rows_without_losing_any()
    {
        var only = Environment.GetEnvironmentVariable("GOODB_CHAIN_SEED");

        var seeds = only is null
            ? Enumerable.Range(Seed, Chains)
            : only.Split(',').Select(int.Parse);

        var outcomes = new ConcurrentDictionary<int, ChainOutcome>();

        await Parallel.ForEachAsync(
            seeds,
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (seed, _) =>
            {
                using var chain = new Chain();

                try
                {
                    outcomes[seed] = await chain.RunAsync(Schemas(seed));
                }
                catch (Exception exception)
                {
                    outcomes[seed] = new ChainOutcome(exception.ToString(), 0, 0, IsWarned: false);
                }

                // The pools hold connections to databases that are dropped, which add up over hundreds of chains.
                NpgsqlConnection.ClearAllPools();
            }
        );

        await HoldAsync(outcomes, only is null);
    }

    [Test]
    public async Task Random_chains_apply_over_rows_of_SQLite_without_losing_any()
    {
        var only = Environment.GetEnvironmentVariable("GOODB_CHAIN_SEED");

        var seeds = only is null
            ? Enumerable.Range(Seed, Chains)
            : only.Split(',').Select(int.Parse);

        var outcomes = new ConcurrentDictionary<int, ChainOutcome>();

        await Parallel.ForEachAsync(
            seeds,
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (seed, _) =>
            {
                using var chain = new SqliteChain();

                try
                {
                    outcomes[seed] = await chain.RunAsync(Schemas(seed));
                }
                catch (Exception exception)
                {
                    outcomes[seed] = new ChainOutcome(exception.ToString(), 0, 0, IsWarned: false);
                }
            }
        );

        await HoldAsync(outcomes, only is null);
    }

    [Test]
    public async Task A_declared_reference_to_a_new_entity_applies_over_rows() =>
        await AppliesOverRowsAsync(
            "entity A { id: Int @primary; } entity K { id: Int @primary; } entity B { id: Int @primary; x: A?; }",
            "entity A { id: Int @primary; } entity K { id: String @primary; } entity N { id: Int @primary; k: K; } "
                + "entity B { id: Int @primary; x: N?; }"
        );

    [Test]
    public async Task A_required_unique_member_is_restored_over_rows_written_without_it() =>
        await AppliesOverRowsAsync(
            "entity E { id: Int @primary; code: Int @unique; }",
            "entity E { id: Int @primary; }",
            "entity E { id: Int @primary; code: Int @unique; }"
        );

    [Test]
    public async Task A_member_is_made_required_and_unique_over_rows_without_a_value() =>
        await AppliesOverRowsAsync(
            "entity E { id: Int @primary; code: Int?; }",
            "entity E { id: Int @primary; code: Int?; other: Int?; }",
            "entity E { id: Int @primary; code: Int?; }",
            "entity E { id: Int @primary; code: Int @unique; other: Int?; }"
        );

    [Test]
    public async Task Sqlite_required_unique_reference_with_fewer_targets_ends_as_warned_refusal()
    {
        using var chain = new SqliteChain();

        var outcome = await chain.RunAsync([
            [("schema/m.goql", "module m; entity Delta { id: Int @primary; code: Uuid; }")],
            [
                (
                    "schema/m.goql",
                    "module m; entity Gamma { id: Int @primary; } entity Delta { id: Int @primary; code: Uuid; }"
                ),
            ],
            [
                (
                    "schema/m.goql",
                    "module m; entity Gamma { id: Int @primary; } entity Delta { id: Int @primary; code: Gamma @unique; }"
                ),
            ],
        ]);

        await Assert.That(outcome.Failure).IsNull();
        await Assert.That(outcome.IsWarned).IsTrue();
    }

    [Test]
    public async Task Sqlite_key_becoming_integer_primary_key_preserves_non_contiguous_rowids()
    {
        using var chain = new SqliteChain();

        var outcome = await chain.RunAsync([
            [
                (
                    "schema/m.goql",
                    "module m; entity Gamma { id: Uuid @primary; note: Int @max(30); owner: Gamma? @unique; } entity Beta { id: Int @primary; owner: Gamma; }"
                ),
            ],
            [
                (
                    "schema/m.goql",
                    "module m; entity Gamma { id: Uuid @primary; note: Int @max(30); owner: Gamma? @unique; } entity Beta { id: Int @primary; owner: Gamma?; }"
                ),
            ],
            [("schema/m.goql", "module m; entity Gamma { id: Long @primary; }")],
        ]);

        await Assert.That(outcome.Failure).IsNull();
        await Assert.That(outcome.IsWarned).IsFalse();
        await Assert.That(outcome.Applied).IsEqualTo(3);
    }

    private static async Task HoldAsync(
        ConcurrentDictionary<int, ChainOutcome> outcomes,
        bool isWhole
    )
    {
        var failures = outcomes
            .Where(x => x.Value.Failure is not null)
            .OrderBy(x => x.Key)
            .Select(x => $"=== seed {x.Key}: {x.Value.Failure}")
            .ToList();

        Console.WriteLine(
            $"chains {outcomes.Count}, migrations applied {outcomes.Values.Sum(x => x.Applied)}, "
                + $"with a todo {outcomes.Values.Sum(x => x.Completed)}, ended by a warned refusal {outcomes.Values.Count(x => x.IsWarned)}, "
                + $"failed {failures.Count}"
        );

        if (Environment.GetEnvironmentVariable("GOODB_CHAIN_REPORT") is { } report)
        {
            await File.WriteAllTextAsync(report, string.Join("\n", failures));
        }

        await Assert.That(failures).IsEmpty();

        // A chain that ends early proves nothing of what follows: many of them would mean that a defect passes for one.
        if (isWhole)
        {
            await Assert.That(outcomes.Values.Count(x => x.IsWarned)).IsLessThan(Chains / 10);
        }
    }

    // Each schema is applied over the rows of those before it, and none is refused.
    private static async Task AppliesOverRowsAsync(params string[] schemas)
    {
        using var chain = new Chain();

        var outcome = await chain.RunAsync([
            .. schemas.Select(x => new[] { ("schema/m.goql", $"module m; {x}") }),
        ]);

        await Assert.That(outcome.Failure).IsNull();
        await Assert.That(outcome.IsWarned).IsFalse();
        await Assert.That(outcome.Applied).IsEqualTo(schemas.Length);
    }

    private static List<IReadOnlyList<(string Path, string Text)>> Schemas(int seed)
    {
        var random = new Random(seed);
        var schema = RandomSchema.Start(random);
        var steps = new List<IReadOnlyList<(string Path, string Text)>> { schema.Files().ToList() };

        while (steps.Count < Length)
        {
            for (var i = random.Next(3); i >= 0; i--)
            {
                schema = schema.Changed(random);
            }

            steps.Add(schema.Files().ToList());
        }

        return steps;
    }
}
