using System.Linq;
using System.Text.RegularExpressions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Errors that show the correction (#434): what each one says to write is built here.</summary>
public sealed class ErrorsThatLeadTests
{
    private const string Schema = """
        module app

        entity Member {
          id: Int @primary
          name: String
          nick: String?
          score: Int?
          age: Int
          done: Bool
          flag: Bool?
          tags: List<String>
          marks: List<Int>
          loans: Set<Loan>
        }

        entity Loan {
          id: Int @primary
          member: Member
        }

        """;

    [Test]
    [Arguments("x.tags = [\"a\"]", "", "tags: List<String>", "x.tags = tags")]
    [Arguments("x.tags += [\"a\", \"b\"]", "", "tags: List<String>", "x.tags += tags")]
    [Arguments("x.marks -= [1, -2]", "", "marks: List<Int>", "x.marks -= marks")]
    // The parameter is a new one.
    [Arguments("x.tags = [\"a\"]", "tags: String, ", "tags2: List<String>", "x.tags = tags2")]
    public async Task A_list_in_the_text_is_told_to_be_a_parameter(
        string assignment,
        string parameters,
        string parameter,
        string instead
    )
    {
        var unit = $"mutation q({parameters}id: Int) {{ update Member x where x.id == id set {{ ";

        await Assert
            .That(Said($"{unit}{assignment} }} }}"))
            .IsEqualTo(
                $"ORM001 GoodbQL syntax error: a list is not written in the text of a unit: for a collection, declare a parameter of the type of the member, as in '{parameter}', and write '{instead}'"
            );

        var corrected = unit.Replace("id: Int", $"id: Int, {parameter}");

        await Assert.That(Said($"{corrected}{instead} }} }}")).IsEmpty();
    }

    // A parameter has no name that the unit gives to something else.
    [Test]
    [Arguments(
        "with tags = (insert Loan l { l.id = id; l.member.id = id } returning l.id)",
        "l.id == tags"
    )]
    [Arguments(
        "atomic { with tags = (insert Loan l { l.id = id; l.member.id = id } returning l.id); delete Loan l where l.id == tags }",
        "l.id == id"
    )]
    [Arguments("delete Loan tags where tags.id == id", "l.id == id")]
    [Arguments(
        "with n = (insert Loan l { l.id = id; l.member.id = id } returning l.id)",
        "l.id == n",
        "function tags(a: Int): Int { a }"
    )]
    public async Task The_parameter_that_a_list_is_told_to_be_takes_no_name_of_the_unit(
        string before,
        string read,
        string declared = ""
    )
    {
        string Unit(string parameters, string value) =>
            $"{declared} mutation q(id: Int{parameters}) {{ {before}; update Member x where x.id == id set {{ x.tags = {value} }}; delete Loan l where {read} }}";

        await Assert
            .That(Said(Unit(string.Empty, "[\"a\"]")))
            .Contains("as in 'tags2: List<String>', and write 'x.tags = tags2'");

        await Assert.That(Said(Unit(", tags2: List<String>", "tags2"))).IsEmpty();
        await Assert.That(Said(Unit(", tags: List<String>", "tags"))).IsNotEmpty();
    }

    [Test]
    [Arguments("x.tags = []", "List<…>")]
    [Arguments("x.tags = [\"a\", 1]", "List<…>")]
    public async Task A_list_of_no_one_type_is_shown_without_it(string assignment, string type)
    {
        await Assert
            .That(
                Said(
                    $"mutation q(id: Int) {{ update Member x where x.id == id set {{ {assignment} }} }}"
                )
            )
            .Contains($"'tags: {type}'");
    }

    // No whole collection is assigned there.
    [Test]
    [Arguments("where x.id == id set { x.name = x.name + [\"a\"] }")]
    [Arguments("where x.tags == [\"a\"] set { x.age = 1 }")]
    public async Task Any_other_list_is_told_as_before(string rest)
    {
        await Assert
            .That(Said($"mutation q(id: Int) {{ update Member x {rest} }}"))
            .StartsWith(
                "ORM001 GoodbQL syntax error: expected a member, a parameter or a literal but found '['"
            );
    }

    [Test]
    [Arguments("m.name == m.nick ?? other", "==", "m.name == (m.nick ?? other)")]
    [Arguments("m.name == m.nick ?? \"x\"", "==", "m.name == (m.nick ?? \"x\")")]
    [Arguments("m.name != m.nick ?? p ?? other", "!=", "m.name != (m.nick ?? p ?? other)")]
    [Arguments("m.name == p ?? other", "==", "m.name == (p ?? other)")]
    [Arguments("m.age > m.score ?? 0", ">", "m.age > (m.score ?? 0)")]
    [Arguments("m.nick ?? other == m.name", "==", "(m.nick ?? other) == m.name")]
    [Arguments("m.nick ?? p ?? other == m.name", "==", "(m.nick ?? p ?? other) == m.name")]
    // The comparison beside '??' is the one that is read before it.
    [Arguments("m.done && m.name == m.nick ?? other", "==", "m.name == (m.nick ?? other)")]
    [Arguments("m.name == m.nick ?? other && m.done", "==", "m.name == (m.nick ?? other)")]
    [Arguments("m.done || m.score ?? 0 < m.age && m.done", "<", "(m.score ?? 0) < m.age")]
    public async Task A_comparison_beside_a_fallback_shows_the_parentheses(
        string condition,
        string comparison,
        string instead
    )
    {
        const string Head = "query q(other: String, p: String?) { from m in Member ";

        var message = $"ORM065 '{comparison}' is read before '??': write '{instead}'";

        await Assert.That(Said($"{Head} where {condition} select m }}")).IsEqualTo(message);
        await Assert.That(Said($"{Head} select {{ v = {condition} }} }}")).IsEqualTo(message);

        var written = condition.Replace(Regex.Replace(instead, "[()]", string.Empty), instead);

        await Assert.That(written).IsNotEqualTo(condition);
        await Assert.That(Said($"{Head} where {written} select m }}")).IsEmpty();
        await Assert.That(Said($"{Head} select {{ v = {written} }} }}")).IsEmpty();
    }

    [Test]
    // The same text with a value that has no form in the message.
    [Arguments(
        "m.name == m.nick ?? \"a\\nb\"",
        "'==' is read before '??': write 'm.name == (m.nick ?? …)'"
    )]
    // No parentheses make these right.
    [Arguments("m.name == m.nick ?? 5", "the two values are a Bool and a Int")]
    [Arguments("(m.name == m.nick) ?? 5", "the two values are a Bool and a Int")]
    [Arguments("m.age > m.id ?? 0", "'??' takes a value that can be null on its left")]
    public async Task A_comparison_that_they_do_not_correct_is_told_as_before(
        string condition,
        string message
    )
    {
        var said = Said($"query q() {{ from m in Member where {condition} select m }}");

        await Assert.That(said).StartsWith("ORM065 " + message);
        await Assert.That(said).DoesNotContain("\n");
    }

    [Test]
    [Arguments("m.name == m.nick ?? false")]
    [Arguments("m.name == m.nick ?? m.done")]
    [Arguments("m.name == m.nick ?? (m.done ? true : false)")]
    [Arguments("m.flag ?? m.name == m.nick")]
    [Arguments("m.flag ?? \"x\" == m.nick")]
    [Arguments("m.done == m.flag ?? m.done")]
    public async Task A_comparison_that_may_be_null_takes_a_Bool(string condition)
    {
        var unit = $"query q() {{ from m in Member where {condition} select m }}";

        await Assert.That(Said(unit)).IsEmpty();
        await Assert.That(Filled.Generated(Schema, unit)).Contains("COALESCE(");
    }

    // The body is read again for each call, where what it is was judged before.
    [Test]
    [Arguments("a == b ?? c", "")]
    [Arguments("c ?? a == b", "")]
    [Arguments("a == b ?? a", "ORM065 '==' is read before '??': write 'a == (b ?? a)'")]
    public async Task The_body_of_a_function_is_read_as_a_unit_is(string body, string message)
    {
        var unit =
            $"function f(a: String, b: String?, c: Bool?) {{ {body} }} query q() {{ from m in Member where m.done select {{ v = f(m.name, m.nick, m.flag) }} }}";

        await Assert.That(Said(unit)).IsEqualTo(message);
    }

    [Test]
    [Arguments(
        "order by any(m.loans) lock m to delete select m",
        "it has the aggregate 'any', which is taken only where it is written in a 'where'"
    )]
    [Arguments(
        "where m.done && count(m.loans) > 1 lock m to delete select m",
        "it has 'count' in its 'where', where only 'any' and 'all' may ask about other rows"
    )]
    [Arguments("lock m to delete select { n = count(m.loans) }", "it has the aggregate 'count'")]
    public async Task A_query_that_locks_says_what_it_cannot_read(string rest, string why)
    {
        await Assert
            .That(Said($"query q() {{ from m in Member {rest} }}"))
            .IsEqualTo($"ORM491 Query 'q' cannot lock rows: {why}");
    }

    private static string Said(string unit) => string.Join('\n', Filled.Diagnostics(Schema, unit));
}
