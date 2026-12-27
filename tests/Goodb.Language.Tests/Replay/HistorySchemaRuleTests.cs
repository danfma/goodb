using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// The schema of the history of migrations is no module's (031, "History of a database").
public sealed class HistorySchemaRuleTests
{
    [Test]
    public async Task A_change_that_is_left_to_decide_does_not_hide_the_rule()
    {
        var replay = Replayed.Run(
            "create module goodb;\ncreate entity A { id: Int @primary; }\ntodo;\n"
        );

        await Assert.That(replay.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM236");
    }

    // Every way for a statement to put tables into that schema, each told at its own line.
    [Test]
    [Arguments("create module goodb;")]
    [Arguments("create module other @schema(\"goodb\");")]
    [Arguments("alter module app @schema(\"goodb\");")]
    [Arguments("rename module app to goodb;")]
    [Arguments("create @table(\"b\", schema: \"goodb\") entity app.B { id: Int @primary; }")]
    [Arguments("alter @table(\"a\", schema: \"goodb\") entity app.A;")]
    [Arguments("declare { rename module app to goodb; } run {}")]
    public async Task A_statement_that_uses_the_schema_of_the_history_is_told(string statement)
    {
        var said = Replayed.Said(
            "create module app;\ncreate entity A { id: Int @primary; }\n" + statement
        );

        await Assert.That(said).StartsWith("ORM236 0001(3,");
        await Assert.That(said).Contains("holds the history of migrations");
    }

    // The same statements after few entities and after many: the rule looks at what a statement touched, and not at
    // the whole schema after each, so they cost about the same.
    [Test]
    public async Task The_rule_costs_what_the_statements_touch_and_not_the_schema_after_each()
    {
        const int changes = 500;

        var overFew = OfTheChanges(500, changes);
        var overMany = OfTheChanges(4000, changes);

        await Assert.That(overMany).IsLessThan(overFew * 3 / 2);
    }

    // A migration that creates the entities and then changes the first ones, one statement each.
    private static MigrationFile Parsed(int entities, int changes) =>
        MigrationParser.Parse(
            "0001_m1.goml",
            "create module app;\n"
                + string.Concat(
                    Enumerable
                        .Range(0, entities)
                        .Select(x => $"create entity E{x} {{ id: Int @primary; }}\n")
                )
                + string.Concat(
                    Enumerable
                        .Range(0, changes)
                        .Select(x => $"alter entity E{x} {{ add n: Int?; }}\n")
                )
        );

    // What the changes allocate: the replay with them less the replay without. The runtime compiles the replay again
    // while it runs, in optimized code that allocates less for each entity, which over thousands of them is as much as
    // the changes themselves cost. So the two are run in turns, the least of each is taken, and the one without goes
    // first: what is compiled between the two can then only make the changes cost less, not more.
    private static long OfTheChanges(int entities, int changes)
    {
        var created = Parsed(entities, 0);
        var changed = Parsed(entities, changes);
        var without = long.MaxValue;
        var with = long.MaxValue;

        for (var round = 0; round < 4; round++)
        {
            without = Math.Min(without, AllocatedOnce(created));
            with = Math.Min(with, AllocatedOnce(changed));
        }

        return with - without;
    }

    private static long AllocatedOnce(MigrationFile file)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var replay = MigrationReplay.Run([file], NamingConvention.SnakeCase);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        return replay.Diagnostics.Count == 0
            ? allocated
            : throw new InvalidOperationException(Replayed.Said(replay));
    }
}
