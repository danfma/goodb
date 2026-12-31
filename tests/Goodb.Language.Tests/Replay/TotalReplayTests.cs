using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Goodb.Language.Tests.Replay.Model;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests.Replay;

// The replay is total: whatever a set of files says, it answers with a schema that lowers or with diagnostics.
public sealed class TotalReplayTests
{
    // The cost of a replay is set against itself and not against a clock: one migration of all the statements, against
    // the same statements in migrations of an eighth each. A replay that is linear does both in about the same time,
    // so that a busy machine slows both alike; a quadratic one takes about eight times longer over the one migration. What is
    // held at once is larger over the one migration, and costs the collector: a linear shape measures from 1 to 3.
    private const int Parts = 8;
    private const int MinRounds = 2;
    private const int Rounds = 5;

    // For a shape whose statements each cost the same: many of them, so that a quadratic part soon outweighs the rest.
    private static readonly Cost PerStatement = new(Statements: 6400, Bound: 4);

    // For a shape whose statements each cost what they touch, which grows with the file: the members of the one entity
    // they alter, or the entities of the module they rename. It grows with the square, and only more than that fails: a
    // statement that costs some times more than it did passes.
    private static readonly Cost PerTouched = new(Statements: 1600, Bound: 20);

    private const string A = "create entity A { id: Int @primary }";

    private static readonly IReadOnlyList<Shape> Shapes =
    [
        new(
            "entities",
            PerStatement,
            "",
            i => $"create entity E{i} {{ id: Int @primary; next: E{i + 1}? }}",
            count => $"create entity E{count} {{ id: Int @primary }}"
        ),
        new("members", PerTouched, A, i => $"alter entity A {{ add a{i}: Int? }}"),
        new(
            "kept members",
            PerTouched,
            A,
            i => $"alter entity A {{ add a{i}: Int? }}; alter entity A {{ keep a{i} }}"
        ),
        new(
            "member renames",
            PerStatement,
            "create entity A { id: Int @primary; a0: Int }",
            i => $"alter entity A {{ rename a{i} to a{i + 1} }}"
        ),
        new(
            "constraints",
            PerTouched,
            A,
            i => $"alter entity A {{ add a{i}: Int; add unique(a{i}, id) }}"
        ),
        // What changes nothing of a key asks nothing of those that refer to it, whose indexes may name its parts (096).
        new(
            "changes of what is referred to",
            PerStatement,
            "create entity H { a: Int; b: Int; n: Int; rules { primary(a, b); index(n, a) } }; "
                + "create entity P { id: Int @primary; h: H; rules { index(h.b) } }",
            i =>
                $"create entity E{i} {{ id: Int @primary; h: H? }}; "
                + "alter entity H { remove index(name: \"h_n_a_idx\"); add index(n, a) }"
        ),
        new(
            "entity renames",
            PerStatement,
            A + "; create entity R0 { id: Int @primary; a: A }",
            i => $"rename entity R{i} to R{i + 1}"
        ),
        new(
            "renamed entities",
            PerStatement,
            A,
            i => $"create entity E{i} {{ id: Int @primary; a: A? }}; rename entity E{i} to F{i}"
        ),
        new(
            "kept columns",
            PerStatement,
            A,
            i => $"create entity E{i} {{ id: Int @primary; a: A? }}; alter entity E{i} {{ keep a }}"
        ),
        new(
            "referrers",
            PerStatement,
            A,
            i => $"create entity E{i} {{ id: Int @primary; a: A? }}",
            _ => "rename entity A to B"
        ),
        new(
            "module renames",
            PerTouched,
            A,
            i =>
                $"create entity E{i} {{ id: Int @primary; a: A? }}; "
                + $"rename module {(i == 0 ? "m" : "n" + i)} to n{i + 1}"
        ),
        new(
            "module renames, with kept columns",
            PerTouched,
            A,
            i =>
                $"create entity E{i} {{ id: Int @primary; a: A? }}; alter entity E{i} {{ keep a }}"
                + (i % 10 == 0 ? $"; rename module {(i == 0 ? "m" : "n" + i)} to n{i + 10}" : "")
        ),
        new(
            "kept entities",
            PerStatement,
            A,
            i => $"create entity E{i} {{ id: Int @primary; a: A? }}; keep entity E{i}",
            _ => "keep entity A"
        ),
    ];

    // A set grows one file at a time and keeps those that replay, so that later files meet a schema with history.
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    public async Task Answers_random_migrations(int part)
    {
        var accepted = 0;
        var refused = 0;

        for (var set = part * 75; set < (part + 1) * 75; set++)
        {
            var random = new RandomMigrations(set);
            var files = new List<MigrationFile> { File(1, "create module m; create module n") };
            var written = new List<string>();
            var model = new SchemaByIdentity();
            model.Apply(files[0]);

            for (var attempt = 0; attempt < 120; attempt++)
            {
                var text = random.Migration(model);
                var file = File(files.Count + 1, text);
                var result = Answer([.. files, file], set, text);

                if (result.Diagnostics.Count == 0)
                {
                    files.Add(file);
                    written.Add(text);
                    Compare(model, file, result, set, written);
                    accepted++;
                }
                else
                {
                    refused++;
                }
            }
        }

        // Both ways have to be walked, or the fuzz proves little.
        await Assert.That(accepted).IsGreaterThan(100);
        await Assert.That(refused).IsGreaterThan(100);
    }

    [Test]
    [NotInParallel]
    public async Task Costs_no_more_than_the_length_of_the_migrations()
    {
        var failures = new List<string>();

        foreach (var shape in Shapes)
        {
            var (growth, rounds) = Growth(shape);

            if (growth >= shape.Cost.Bound)
            {
                failures.Add(
                    $"{shape.Name}: {growth:F2} >= {shape.Cost.Bound} (whole/parts ms: {rounds})"
                );
            }
        }

        await Assert.That(string.Join("\n", failures)).IsEqualTo(string.Empty);
    }

    private static void Compare(
        SchemaByIdentity model,
        MigrationFile file,
        ReplayResult result,
        int seed,
        List<string> written
    )
    {
        var differences = Differences(model, file, result);

        if (differences.Count > 0)
        {
            throw new InvalidOperationException(
                $"Seed {seed}:\n{string.Join("\n", differences)}\nafter\n{string.Join("\n---\n", written)}"
            );
        }
    }

    private static IReadOnlyList<string> Differences(
        SchemaByIdentity model,
        MigrationFile file,
        ReplayResult result
    )
    {
        try
        {
            model.Apply(file);

            return Agreement.Differences(model, result.Final);
        }
        catch (InvalidOperationException error)
        {
            return [$"the model cannot follow what was accepted: {error}"];
        }
    }

    // What one migration of all the statements takes over what the same statements take in parts. The best of each
    // over the rounds, which run at least twice so a single pause during the parts cannot pass a quadratic shape.
    private static (double Growth, string Rounds) Growth(Shape shape)
    {
        var whole = shape.Migration(shape.Cost.Statements);
        var part = shape.Migration(shape.Cost.Statements / Parts);
        var bestWhole = TimeSpan.MaxValue;
        var bestParts = TimeSpan.MaxValue;
        var growth = double.MaxValue;
        var rounds = new List<string>();
        Time(part, 1);

        for (
            var round = 0;
            round < Rounds && (round < MinRounds || growth >= shape.Cost.Bound);
            round++
        )
        {
            // The whole first: what is not compiled yet costs it and not the parts, and another round mends that.
            var one = Time(whole, 1);
            var parts = Time(part, Parts);
            bestWhole = one < bestWhole ? one : bestWhole;
            bestParts = parts < bestParts ? parts : bestParts;
            growth = bestWhole / bestParts;
            rounds.Add($"{one.TotalMilliseconds:F0}/{parts.TotalMilliseconds:F0}");
        }

        return (growth, string.Join(", ", rounds));
    }

    private static TimeSpan Time(MigrationFile file, int times)
    {
        GC.Collect();
        var watch = Stopwatch.StartNew();

        for (var i = 0; i < times; i++)
        {
            var result = MigrationReplay.Run([file], NamingConvention.SnakeCase);

            if (result.Diagnostics.Count > 0)
            {
                throw new InvalidOperationException(Replayed.Said(result));
            }
        }

        return watch.Elapsed;
    }

    private static MigrationFile File(int number, string text) =>
        MigrationParser.Parse($"migrations/{number:D4}_m{number}.goml", text);

    // The replay, and everything that reads its schemas; a failure names the set and the file that did it.
    private static ReplayResult Answer(IReadOnlyList<MigrationFile> files, int set, string text)
    {
        try
        {
            var result = MigrationReplay.Run(files, NamingConvention.SnakeCase);

            if (result.Diagnostics.Count == 0)
            {
                Replayed.Sql(result.Final);
            }
            else if (result.Diagnostics.Any(x => x.Location is null))
            {
                throw new InvalidOperationException("A diagnostic without a place.");
            }

            foreach (var step in result.Steps.Skip(Math.Max(0, result.Steps.Count - 6)))
            {
                _ = step.After.Columns.Count + step.After.Entities.Count + step.After.Modules.Count;
            }

            return result;
        }
        catch (Exception error)
        {
            var said = string.Join("\n", files.Select(x => x.Path));

            throw new InvalidOperationException(
                $"Set {set}, {said}, last:\n{text}\n{error}",
                error
            );
        }
    }

    // How many statements a shape is measured with, and the growth that fails it.
    private readonly record struct Cost(int Statements, double Bound);

    // A migration of as many statements as asked for, with what stands before them and after them.
    private sealed record Shape(
        string Name,
        Cost Cost,
        string Start,
        Func<int, string> Statement,
        Func<int, string>? End = null
    )
    {
        public MigrationFile Migration(int count)
        {
            var text = new StringBuilder("create module m\n").AppendLine(Start);

            for (var i = 0; i < count; i++)
            {
                text.AppendLine(Statement(i));
            }

            return File(1, text.AppendLine(End?.Invoke(count)).ToString());
        }
    }
}
