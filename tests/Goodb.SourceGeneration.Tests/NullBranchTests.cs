using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>113: <c>null</c> in a branch of a <c>? :</c> wherever a value is computed.</summary>
public sealed class NullBranchTests
{
    private const string Functions = """
        function kept(keep: Bool, value: String) { keep ? value : null }
        function required(value: String): String { value }
        function optional(value: String?): String? { value }
        function root(value: Double): Double = "sqrt"

        """;

    [Test]
    [Arguments("from a in Author select { n = keep ? a.name : null }")]
    [Arguments("from a in Author select { n = keep ? null : other ? null : a.name }")]
    [Arguments("from a in Author select { n = keep ? (other ? text : null) : null }")]
    [Arguments("from a in Author select { n = kept(keep, a.name) }")]
    [Arguments("from a in Author select { n = optional(keep ? a.name : null) }")]
    [Arguments("from a in Author let n = keep ? a.name : null; select { a.id; n }")]
    [Arguments("from a in Author where a.name == (keep ? \"x\" : null) select a")]
    [Arguments("from a in Author where keep ? null : a.id == key select a")]
    [Arguments("from a in Author order by keep ? a.name : null descending, a.id select a")]
    [Arguments(
        "from a in Article where a.created > (keep ? \"2026-01-02T00:00:00Z\" : null) select a"
    )]
    [Arguments(
        "from a in Article group a by kind = (keep ? a.title : null) into g select { g.kind }"
    )]
    public async Task A_branch_of_any_value_may_be_null(string query)
    {
        var unit = Unit(query);

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
    }

    [Test]
    [Arguments("keep ? a.words : null", "int?")]
    [Arguments("keep ? null : a.created", "global::System.DateTime?")]
    [Arguments("(keep ? a.words : null) + 1", "int?")]
    [Arguments("(keep ? a.words : null) == 1", "bool?")]
    [Arguments("(keep ? a.words : null) ?? 1", "int")]
    [Arguments("kept(keep, a.title)", "string?")]
    public async Task The_result_may_be_missing(string value, string type)
    {
        var generated = UnitRun.Generated(Unit($"from a in Article select {{ n = {value} }}"));

        await Assert.That(generated).Contains($"QResult({type} N)");
    }

    [Test]
    [Arguments("select { n = required(keep ? text : null) }", "ORM373", "'value' takes no null")]
    [Arguments(
        "from a in Author where a.name == (keep ? missing : null) select a",
        "ORM065",
        "'missing' may be missing"
    )]
    [Arguments(
        "from a in Author where (keep ? a.id == key : null) && a.name == (keep ? null : missing) select a",
        "ORM065",
        "'missing' may be missing"
    )]
    [Arguments("select { n = keep ? null : null }", "ORM065", "write a value in one of them")]
    [Arguments(
        "select { n = keep ? text : (other ? null : null) }",
        "ORM065",
        "write a value in one of them"
    )]
    [Arguments(
        "from a in Author order by keep ? null : null select a",
        "ORM065",
        "write a value in one of them"
    )]
    [Arguments("select { n = text ?? null }", "ORM001", "or as a branch of a '? :'")]
    [Arguments("select { n = null }", "ORM001", "'null'")]
    public async Task What_reads_it_is_held_to_it(string query, string id, string expected)
    {
        var diagnostics = UnitRun.Diagnostics(Unit(query));

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(id);
        await Assert.That(diagnostics[0]).Contains(expected);
    }

    [Test]
    public async Task A_declared_result_without_a_mark_refuses_it()
    {
        var diagnostics = UnitRun.Diagnostics(
            "function kept(keep: Bool, value: String): String { keep ? value : null }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM702");
        await Assert.That(diagnostics[0]).Contains("String?");
    }

    [Test]
    public async Task Two_null_branches_are_told_once_in_the_body()
    {
        var diagnostics = UnitRun.Diagnostics(
            "function none(keep: Bool) { keep ? null : null }\nquery q() { select { n = none(true) } }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM065");
    }

    [Test]
    [Arguments("a.nick = (keep ? a.name : null) ?? \"x\"")]
    [Arguments("a.name = (keep ? a.name : null) ?? \"x\"")]
    [Arguments("a.nick = (keep ? a.name : null) + \"x\"")]
    [Arguments("a.nick ??= keep ? a.name : null")]
    public async Task An_operand_of_an_assigned_value_may_have_it(string assignment)
    {
        await Assert.That(UnitRun.Diagnostics(Mutation(assignment))).IsEmpty();
    }

    // A new line ends the 'let' (090), whatever the next one starts with.
    [Test]
    [Arguments("(k ?? 0) + 1")]
    [Arguments("1 + (k ?? 0)")]
    [Arguments("\"n\" + text")]
    [Arguments("!(keep)")]
    [Arguments("k")]
    public async Task A_line_ends_after_it(string result)
    {
        var diagnostics = UnitRun.Diagnostics(
            "function f(keep: Bool, v: Int, text: String) {\n  let k = keep ? v : null\n  "
                + result
                + "\n}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // A missing key meets no row, and each call would insert one more.
    [Test]
    [Arguments("(keep ? text : null)")]
    [Arguments("(keep ? text : null) + \"x\"")]
    [Arguments("lower(keep ? text : null)")]
    [Arguments("other ?? (keep ? text : null)")]
    [Arguments("kept(keep, text)")]
    [Arguments("(keep ? doc : null)[\"k\"] as String")]
    [Arguments("optional(kept(keep, text)) + \"x\"")]
    [Arguments("((keep ? text : null) == text ? text : (other ?? kept(keep, text)))")]
    public async Task The_key_of_a_matched_by_refuses_it_under_an_operator_too(string key)
    {
        var diagnostics = UnitRun.Diagnostics(
            Functions
                + "entity Label { id: Int @primary @generated; name: String? @unique; hits: Int }\n"
                + "mutation m(keep: Bool, text: String, other: String?, doc: Json) { "
                + $"update Label l matched by l.name == {key} {{ l.hits = 1 }} else insert {{ l.hits = 1 }} }}"
        );

        // 'lower' also warns of what it does on SQLite.
        var refused = diagnostics.Where(x => !x.StartsWith("ORM066"));

        await Assert.That(refused.Single()).Contains("a missing value meets no row");
    }

    [Test]
    public async Task The_key_of_a_matched_by_refuses_a_comparison_with_it()
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Flag { id: Int @primary @generated; on: Bool? @unique; hits: Int }\n"
                + "mutation m(keep: Bool, n: Int) { "
                + "update Flag f matched by f.on == ((keep ? n : null) == 1) { f.hits = 1 } else insert { f.hits = 1 } }"
        );

        await Assert.That(diagnostics.Single()).Contains("a missing value meets no row");
    }

    [Test]
    [Arguments("(keep ? 1 : null) * 2")]
    [Arguments("-(keep ? 1 : null)")]
    [Arguments("one(keep)")]
    public async Task An_addition_refuses_it_under_an_operator_too(string value)
    {
        var diagnostics = UnitRun.Diagnostics(
            "function one(keep: Bool) { keep ? 1 : null }\n"
                + "mutation m(id: Uuid, keep: Bool) { update Article a where a.id == id set { a.rating += "
                + value
                + " } }"
        );

        await Assert.That(diagnostics.Single()).Contains("only assigned with '='");
    }

    [Test]
    public async Task The_key_of_an_item_takes_it_where_it_is_read_and_not_where_it_is_written()
    {
        const string box = "entity Box { id: Int @primary; labels: Map<String, String> }\n";

        var read = UnitRun.Diagnostics(
            box
                + "query q(keep: Bool) { from b in Box select { n = b.labels[keep ? \"a\" : null] } }"
        );

        var written = UnitRun.Diagnostics(
            box
                + "mutation m(id: Int, keep: Bool) { update Box b where b.id == id set { b.labels[keep ? \"a\" : null] = \"x\" } }"
        );

        await Assert.That(read).IsEmpty();
        await Assert.That(written.Single()).StartsWith("ORM065");
    }

    [Test]
    public async Task A_required_member_refuses_what_is_computed_from_it()
    {
        var diagnostics = UnitRun.Diagnostics(Mutation("a.name = (keep ? a.name : null) + \"x\""));

        await Assert.That(diagnostics.Single()).StartsWith("ORM065");
        await Assert.That(diagnostics[0]).Contains("'name' is required");
    }

    private static string Unit(string query) =>
        Functions
        + "query q(keep: Bool, other: Bool, text: String, missing: String?, key: Uuid) { "
        + query
        + " }";

    private static string Mutation(string assignment) =>
        "mutation m(id: Uuid, keep: Bool) { update Author a where a.id == id set { "
        + assignment
        + " } }";
}
