using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a <c>postgres::no_overlap</c> (108).</summary>
public sealed class CreateNoOverlapTests
{
    private const string MayFail =
        "Rows that exist may not satisfy this; apply fails then (ORM244).";

    private const string Check = "check(starts < ends)";

    private const string OfDays = "postgres::no_overlap(starts, ends, per: room, name: \"one\")";

    private const string WithItsEnd =
        "postgres::no_overlap(starts, ends, per: room, includes_end: true, name: \"one\")";

    private static readonly string[] Rules =
    [
        "",
        "postgres::no_overlap(starts, ends);",
        "postgres::no_overlap(starts, ends, per: room);",
        "postgres::no_overlap(starts, ends, per: (code, room), where: note is null, name: \"one\");",
        "postgres::no_overlap(starts, ends, per: room, where: \"note = 'a'\", language: \"sql\", name: \"sql_one\");",
        "postgres::no_overlap(starts, ends, per: room); postgres::no_overlap(starts, ends, per: code);",
        "postgres::index(starts, ends);",
    ];

    private static readonly string[] InOrderOfAChange =
    [
        "remove postgres::no_overlap",
        "declare {",
        "alter starts",
        "todo\n",
        "add postgres::no_overlap",
    ];

    [Test]
    public async Task Each_change_replays_and_leaves_nothing_for_a_second_create()
    {
        foreach (var before in Rules)
        {
            foreach (var after in Rules)
            {
                var first = Of([], Schema(before));
                var second = Of([first], Schema(after));
                string[] files = [first, .. second.Length == 0 ? [] : new[] { second }];

                await Assert
                    .That(Of(files, Schema(after)))
                    .IsEqualTo(string.Empty)
                    .Because($"'{before}' became '{after}': {second}");
            }
        }
    }

    [Test]
    public async Task The_check_comes_first_and_both_warn()
    {
        var text = Of([Of([], Schema("", check: ""))], Schema(Rules[2]));

        await Assert.That(text).Contains($"add {Check}");
        await Assert.That(text).Contains("add postgres::no_overlap(starts, ends, per: room)");
        await Assert.That(text.Split(MayFail).Length).IsEqualTo(3).Because(text);

        await Assert
            .That(text.IndexOf(Check, StringComparison.Ordinal))
            .IsLessThan(text.IndexOf("no_overlap", StringComparison.Ordinal));
    }

    [Test]
    public async Task What_it_removes_is_named()
    {
        var text = Of([Of([], Schema(Rules[2]))], Schema(""));

        await Assert
            .That(text)
            .Contains("remove postgres::no_overlap(name: \"stay_room_id_starts_ends_excl\")");
    }

    // PostgreSQL drops the rule without a word with a column of 'per:', and drops no column of the period.
    [Test]
    [Arguments("room", false)]
    [Arguments("ends", false)]
    [Arguments("starts", false)]
    [Arguments("note", true)]
    public async Task It_is_removed_before_a_member_of_it_goes(string member, bool isOfCondition)
    {
        var rule = isOfCondition
            ? "postgres::no_overlap(starts, ends, per: room, where: note is null);"
            : Rules[2];

        var isOfPeriod = member is "starts" or "ends";
        var after = Without(member, isOfPeriod ? Schema("", check: "") : Schema(""));

        var text = Of([Of([], Schema(rule))], after);
        var removed = text.IndexOf("remove postgres::no_overlap", StringComparison.Ordinal);

        await Assert.That(removed).IsGreaterThan(0).Because(text);

        var gone = new[] { $"keep {member}", $"drop {member}" }
            .Select(x => text.IndexOf(x, StringComparison.Ordinal))
            .Max();

        await Assert.That(gone).IsGreaterThan(removed).Because(text);
    }

    [Test]
    public async Task A_rename_says_that_its_SQL_stays_as_it_is()
    {
        const string rule =
            "postgres::no_overlap(starts, ends, where: \"code <> ''\", language: \"sql\", name: \"one\");";

        var first = Of([], Schema(rule));
        var after = Schema(rule).Replace("room:", "place:", StringComparison.Ordinal);

        await Assert
            .That(Of([first], after))
            .Contains(
                "A rename leaves SQL as it is written: the 'postgres::no_overlap' \"one\" has"
            );
    }

    [Test]
    public async Task A_rename_keeps_it()
    {
        const string renames =
            "alter entity Stay { rename room to place; rename starts to begins }";

        var first = Of([], Schema(Rules[2]));

        var after = Schema(
                "postgres::no_overlap(begins, ends, per: place);",
                check: "check(begins < ends);"
            )
            .Replace("starts:", "begins:")
            .Replace("room:", "place:");

        await Assert.That(Of([first, "module app; " + renames], after)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_change_of_the_type_of_the_period_removes_it_before_and_adds_it_after()
    {
        var after = Schema(Rules[2])
            .Replace("starts: DateTime", "starts: LocalDateTime")
            .Replace("ends: DateTime", "ends: LocalDateTime");

        var first = Of([], Schema(Rules[2]));

        // None of the types becomes another by itself, so its SQL is for a person to write.
        var text = Of([first], after);

        var places = InOrderOfAChange
            .Select(x => text.IndexOf(x, StringComparison.Ordinal))
            .ToList();

        await Assert.That(places.All(x => x > 0)).IsTrue().Because(text);
        await Assert.That(places).IsInOrder().Because(text);
    }

    [Test]
    [Arguments(
        "alter entity Stay { add postgres::no_overlap(starts, ends) }",
        "needs a check that a period has a length"
    )]
    [Arguments(
        "alter entity Stay { remove postgres::no_overlap(name: \"by_code\") }",
        "has no 'postgres::no_overlap' named 'by_code'"
    )]
    [Arguments(
        "alter entity Stay { add check(starts < ends); add postgres::no_overlap(starts, ends, name: \"one\"); remove index(name: \"one\") }",
        "has no index named 'one'"
    )]
    [Arguments(
        "alter entity Stay { add check(starts < ends); add postgres::no_overlap(starts, ends, per: code) }",
        "needs the extension btree_gist"
    )]
    [Arguments(
        "alter entity Stay { remove no_overlap(name: \"one\") }",
        "postgres::no_overlap(name: "
    )]
    [Arguments(
        "alter entity Stay { add check(starts <= ends); add postgres::no_overlap(starts, ends, includes_end: true) }",
        "would collide"
    )]
    [Arguments(
        "alter entity Stay { remove sqlite::no_overlap(name: \"one\") }",
        "write 'postgres::no_overlap(…)'"
    )]
    public async Task What_a_file_cannot_say_is_refused(string change, string said)
    {
        const string bare =
            "create module app; create entity Stay { id: Int @primary; code: String; starts: DateTime; ends: DateTime; "
            + "rules { index(code, id, name: \"by_code\") } }";

        var diagnostics = Goodb
            .SourceGeneration.Replay.MigrationReplay.Run(
                [
                    Goodb.SourceGeneration.Parsing.Migrations.MigrationParser.Parse(
                        "migrations/0001_m.goml",
                        bare
                    ),
                    Goodb.SourceGeneration.Parsing.Migrations.MigrationParser.Parse(
                        "migrations/0002_m.goml",
                        "module app; " + change
                    ),
                ],
                NamingConvention.SnakeCase,
                TargetDatabase.PostgreSql
            )
            .Diagnostics;

        await Assert.That(string.Join("\n", diagnostics.Select(x => x.Message))).Contains(said);
    }

    [Test]
    public async Task The_same_members_with_and_without_their_end_are_two_rules()
    {
        foreach (var (before, after) in new[] { (OfDays, WithItsEnd), (WithItsEnd, OfDays) })
        {
            var first = Of([], Days(before));
            await Assert.That(first).Contains(before);

            var second = Of([first], Days(after));

            var removed = second.IndexOf(
                "remove postgres::no_overlap(name: \"one\")",
                StringComparison.Ordinal
            );

            var added = second.IndexOf($"add {after}", StringComparison.Ordinal);

            await Assert.That(removed).IsGreaterThan(0).Because(second);
            await Assert.That(added).IsGreaterThan(removed).Because(second);
            await Assert.That(second).Contains(MayFail);
            await Assert.That(Of([first, second], Days(after))).IsEqualTo(string.Empty);
        }
    }

    [Test]
    public async Task What_says_the_default_of_the_end_changes_nothing()
    {
        var said = OfDays.Replace(
            "per: room",
            "per: room, includes_end: false",
            StringComparison.Ordinal
        );

        var first = Of([], Days(said));

        await Assert.That(first).DoesNotContain("includes_end");
        await Assert.That(Of([first], Days(OfDays))).IsEqualTo(string.Empty);

        var written = first.Replace(OfDays, said, StringComparison.Ordinal);

        await Assert.That(written).Contains("includes_end: false");
        await Assert.That(Of([written], Days(OfDays))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task An_adopted_one_with_its_end_is_that_of_the_schema()
    {
        string[] files =
        [
            Of([], Days("")),
            $"module app; alter entity Stay {{ adopt {WithItsEnd} }}",
        ];

        await Assert.That(Of(files, Days(WithItsEnd))).IsEqualTo(string.Empty);
        await Assert.That(Of(files, Days(OfDays))).Contains($"add {OfDays}");
    }

    private static string Days(string rule) =>
        Schema(rule)
            .Replace("starts: DateTime", "starts: Date", StringComparison.Ordinal)
            .Replace("ends: DateTime", "ends: Date", StringComparison.Ordinal);

    private static string Without(string member, string schema) =>
        string.Join(
            "\n",
            schema.Split('\n').Where(x => !x.StartsWith(member + ":", StringComparison.Ordinal))
        );

    private static string Of(string[] migrations, string schema) =>
        CreatedFor(TargetDatabase.PostgreSql, migrations, schema);

    private static string Schema(string rules, string check = Check + ";") =>
        $$"""
            module app
            postgres::extension btree_gist
            entity Room { id: Int @primary }
            entity Stay {
            id: Int @primary
            code: String
            note: String?
            room: Room
            starts: DateTime
            ends: DateTime
            rules { index(code, id); {{check}} {{rules}} }
            }
            """;
}
