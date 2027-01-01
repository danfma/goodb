using System;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>returning</c> takes members of the row, and says so of a value with a name (#370).</summary>
public sealed class ReturningValueTests
{
    private const string Update =
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.words = 1 } returning one ";

    [Test]
    [Arguments("{ a.id; n = a.words - 1 }")]
    [Arguments("{ n = a.words; a.id }")]
    [Arguments("n = a.words - 1")]
    [Arguments("{\n a.id\n n = 1\n }")]
    public async Task A_value_with_a_name_is_told_what_returning_takes(string returning)
    {
        var diagnostics = UnitRun.Diagnostics(Update + returning + " }");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 'n':");
        await Assert.That(diagnostics[0]).Contains("'returning' takes members of the row");
        await Assert.That(diagnostics[0]).Contains("'{ a.id }'");
        await Assert.That(diagnostics[0]).DoesNotContain("a.n");
    }

    [Test]
    [Arguments("total: Int; number: Int @primary", "{ s.number }")]
    [Arguments(
        "total: Int; shop: Int; number: Int; rules { primary(shop, number) }",
        "{ s.shop; s.number }"
    )]
    [Arguments(
        "total: Int; shop: Author; number: Int; rules { primary(shop, number) }",
        "{ s.number }"
    )]
    [Arguments("total: Int; rank: Int", "{ s.total }")]
    public async Task The_example_is_the_key_of_the_entity(string members, string example)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"entity Sale {{ {members} }} mutation m() {{ update Sale s where s.total == 0 set {{ s.total = 1 }} returning {{ n = 1 }} }}"
        );

        await Assert.That(diagnostics.Single()).Contains($"as '{example}', and no 'n = …'");

        var computed = UnitRun.Diagnostics(
            $"entity Sale {{ {members} }} mutation m() {{ update Sale s where s.total == 0 set {{ s.total = 1 }} returning s.total + 1 }}"
        );

        await Assert.That(computed.Single()).Contains($"as '{example}', and no 's.total + …'");
    }

    // The value is not read, so the rest of the unit is not either, and no example is known.
    [Test]
    [Arguments("{ a.id; n = a. }")]
    [Arguments("n = count(from b in Article)")]
    public async Task A_value_that_cannot_be_read_is_told_the_same_alone(string returning)
    {
        var diagnostics = UnitRun.Diagnostics(Update + returning + " }");

        await Assert
            .That(diagnostics.Single())
            .Contains("'returning' takes members of the row as they are, and no 'n = …'");
    }

    [Test]
    [Arguments("lower(a.title)", "lower(…)")]
    [Arguments("std.lower(a.title)", "std.lower(…)")]
    [Arguments("a.words + 1", "a.words + …")]
    [Arguments("a.words\n + 1", "a.words + …")]
    [Arguments("a.words ?? 1", "a.words ?? …")]
    [Arguments("a.words > 1", "a.words > …")]
    [Arguments("a.words > 1 ? 1 : 2", "a.words > …")]
    [Arguments("a.words as Long", "a.words as …")]
    [Arguments("a.title is null", "a.title is …")]
    [Arguments("-a.words", "-…")]
    [Arguments("!a.words", "!…")]
    [Arguments("(a.words)", "(…)")]
    [Arguments("a.done and a.done", "a.done and …")]
    [Arguments("true", "true")]
    [Arguments("null", "null")]
    [Arguments("1", "1")]
    [Arguments("1e3", "1e3")]
    [Arguments("a.title[1]", "a.title[…]")]
    [Arguments("\"x\"", "\"x\"")]
    public async Task A_computed_value_is_told_once_at_its_start(string value, string written)
    {
        foreach (var (before, after) in new[] { ("", ""), ("{ ", " }"), ("{ a.id; ", " }") })
        {
            var diagnostics = UnitRun.Diagnostics(Update + before + value + after + " }");

            await Assert.That(diagnostics).Count().IsEqualTo(1);
            await Assert.That(diagnostics[0]).StartsWith("ORM001");
            await Assert.That(diagnostics[0]).Contains("'returning' takes members of the row");
            await Assert.That(diagnostics[0]).Contains($"and no '{written}'");
            await Assert.That(diagnostics[0]).Contains("in a query that reads the row");

            var error = UnitRun.Of(Update + before + value + after + " }").Diagnostics.Single();

            await Assert
                .That(error.Location.GetLineSpan().StartLinePosition.Character)
                .IsEqualTo((Update + before).Length);
        }
    }

    [Test]
    public async Task Parentheses_on_the_line_after_a_member_are_a_value_of_their_own()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{\n a.id\n (a.words)\n } }");

        await Assert.That(diagnostics.Single()).Contains("and no '(…)'");
    }

    [Test]
    [Arguments("n = a.words")]
    [Arguments("a.words + 1")]
    public async Task A_binding_whose_value_is_used_is_told_once(string value)
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid) { atomic { with w = (update Article a where a.id == id set { a.words = 1 } returning "
                + value
                + ")\n update Article b where b.id == id set { b.words = w } } }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM001");
    }

    // A word of the language on the next line is a name there.
    [Test]
    public async Task A_word_on_the_line_after_a_member_is_no_part_of_it()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{\n a.id\n like\n } }");

        await Assert.That(diagnostics.Single()).Contains("ORM024 'like':");
    }

    [Test]
    public async Task A_command_after_a_member_is_no_part_of_it()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid) { atomic { with w = (update Article a where a.id == id set { a.words = 1 } returning { a.words })\n"
                + " update Article b where b.id == id set { b.words = 2 } returning b\n } }"
        );

        await Assert
            .That(diagnostics.Where(x => x.StartsWith("ORM001", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task A_member_without_its_alias_is_still_told_to_have_it()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{ a.id; words } }");

        await Assert.That(diagnostics.Single()).Contains("ORM024 'words':");
        await Assert.That(diagnostics.Single()).Contains("write 'a.words'");
    }
}
