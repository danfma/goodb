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
    private const int Size = 3000;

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
            var files = new List<MigrationFile> { File(1, "create module m; create module n;") };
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
        const string A = "create entity A { @primary id: Int; }";

        var shapes = new Dictionary<string, TimeSpan>
        {
            ["entities"] = Time(
                "",
                i => $"create entity E{i} {{ @primary id: Int; next: E{i + 1}?; }}",
                "create entity E" + Size + " { @primary id: Int; }"
            ),
            ["members"] = Time(A, i => $"alter entity A {{ add a{i}: Int?; }}"),
            ["kept members"] = Time(
                A,
                i => $"alter entity A {{ add a{i}: Int?; }} alter entity A {{ keep a{i}; }}"
            ),
            ["member renames"] = Time(
                "create entity A { @primary id: Int; a0: Int; }",
                i => $"alter entity A {{ rename a{i} to a{i + 1}; }}"
            ),
            ["constraints"] = Time(
                A,
                i => $"alter entity A {{ add a{i}: Int; add @unique(a{i}, id); }}"
            ),
            ["entity renames"] = Time(
                A + " create entity R0 { @primary id: Int; a: A; }",
                i => $"rename entity R{i} to R{i + 1};"
            ),
            ["referrers"] = Time(
                A,
                i => $"create entity E{i} {{ @primary id: Int; a: A?; }}",
                "rename entity A to B;"
            ),
            ["module renames"] = Time(
                A,
                i =>
                    $"create entity E{i} {{ @primary id: Int; a: A?; }} "
                    + $"rename module {(i == 0 ? "m" : "n" + i)} to n{i + 1};"
            ),
            ["module renames with kept columns"] = Time(
                A,
                i =>
                    $"create entity E{i} {{ @primary id: Int; a: A?; }} alter entity E{i} {{ keep a; }} "
                    + (i % 10 == 0 ? $"rename module {(i == 0 ? "m" : "n" + i)} to n{i + 10};" : "")
            ),
            ["kept entities"] = Time(
                A,
                i => $"create entity E{i} {{ @primary id: Int; a: A?; }} keep entity E{i};",
                "keep entity A;"
            ),
        };

        foreach (var (shape, elapsed) in shapes)
        {
            await Assert.That(elapsed).IsLessThan(TimeSpan.FromSeconds(20)).Because(shape);
        }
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

    // As many statements as the size, in one migration.
    private static TimeSpan Time(string start, Func<int, string> statement, string end = "")
    {
        var text = new StringBuilder("create module m;\n").AppendLine(start);

        for (var i = 0; i < Size; i++)
        {
            text.AppendLine(statement(i));
        }

        var file = File(1, text.AppendLine(end).ToString());
        var watch = Stopwatch.StartNew();
        var result = MigrationReplay.Run([file], NamingConvention.SnakeCase);

        return result.Diagnostics.Count == 0
            ? watch.Elapsed
            : throw new InvalidOperationException(Replayed.Said(result));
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
}
