using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>035: what a broken or half-written alias says, and what a message about a member names.</summary>
public sealed class AliasReviewTests
{
    [Test]
    [Arguments("query q() { from e in E select { v = e.x } }")]
    [Arguments("query q() { from e in E where e.x == 1 select e }")]
    [Arguments(
        "mutation m() { insert E e { e.id = \"00000000-0000-0000-0000-000000000000\" e.x = 1 } }"
    )]
    public async Task Units_over_what_a_broken_alias_left_out_say_nothing_more(string unit)
    {
        var result = GeneratedOutput.Run(
            (
                "schema/app.goql",
                "module app; alias K = Nope; entity E { @primary id: Uuid; x: K; }"
            ),
            ("schema/units.goql", $"module app; {unit}")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM320"]);
    }

    [Test]
    [Arguments("alias")]
    [Arguments("alias A")]
    [Arguments("alias A =")]
    public async Task A_half_written_alias_does_not_take_the_declaration_that_follows(string alias)
    {
        var result = GeneratedOutput.Run(
            $$"""
            module app;
            {{alias}}
            entity E { @primary id: Uuid; }
            query q() { from e in E select e }
            """
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    public async Task A_half_written_alias_does_not_take_the_annotated_declaration_that_follows()
    {
        var result = GeneratedOutput.Run(
            "module app; alias A = @table(\"t\") entity E { @primary id: Uuid; } query q() { from e in E select e }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    public async Task A_refused_trait_takes_nothing_over_whichever_comes_first()
    {
        var result = GeneratedOutput.Run(
            "module app; trait A { n: Int; } entity A { @primary id: Uuid; } entity B { @primary id: Uuid; x: A; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM323"]);
    }

    [Test]
    [Arguments(
        "alias Money = K; entity K { n: Int; } entity B { @primary id: Int; x: Money; }",
        "Money"
    )]
    [Arguments("alias L = K; entity K { n: Int; } entity B { @primary id: Int; x: L?; }", "L")]
    public async Task A_refused_target_is_named_as_written_and_as_what_it_is(
        string schema,
        string alias
    )
    {
        var result = GeneratedOutput.Run($"module app; {schema}");

        await Assert.That(GeneratedOutput.Messages(result)[0]).Contains($"'{alias} = ");
    }

    [Test]
    [Arguments("@generated x: Text;", "ORM155")]
    [Arguments("@default(std::now()) x: Text;", "ORM156")]
    [Arguments("@default(1) x: Text;", null)]
    [Arguments("@concurrency x: Text;", "ORM030")]
    [Arguments("@one_of(1) x: Text;", null)]
    [Arguments("@check(x > 1) x: Text;", null)]
    public async Task Each_message_about_a_member_names_its_alias(string member, string? id)
    {
        var result = GeneratedOutput.Run(
            $"module app; alias Text = String; entity B {{ @primary id: Int; {member} }}"
        );

        await Assert.That(result.Diagnostics).IsNotEmpty();

        if (id is not null)
        {
            await Assert.That(GeneratedOutput.Ids(result)).Contains(id);
        }

        await Assert.That(string.Join(" ", GeneratedOutput.Messages(result))).Contains("Text");
    }

    [Test]
    [Arguments("mutation m() { insert B b { b.id = 1 b.n = \"x\" } }")]
    [Arguments("mutation m(v: String) { insert B b { b.id = 1 b.n = v } }")]
    [Arguments("query q(v: String) { from b in B where b.n == v select b }")]
    [Arguments("query q() { from b in B where b.n == \"x\" select b }")]
    [Arguments("query q() { from b in B where b.id in b.n select b }")]
    public async Task A_unit_message_about_a_member_names_its_alias(string unit)
    {
        var aliased = GeneratedOutput.Run(
            $"module app; alias Count = Int; entity B {{ @primary id: Int; n: Count; }} {unit}"
        );
        var written = GeneratedOutput.Run(
            $"module app; entity B {{ @primary id: Int; n: Int; }} {unit}"
        );

        // What is said of the type of the member is said of its alias; a unit that says nothing of it says the same.
        var expected = GeneratedOutput.Messages(written).Select(x => x.Replace(" Int", " Count"));

        await Assert.That(GeneratedOutput.Messages(aliased)).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_list_alias_that_a_parameter_cannot_take_is_named()
    {
        var result = GeneratedOutput.Run(
            "module app; entity B { @primary id: Int; } alias Bs = List<B>; query q(p: Bs) { from b in B select b }"
        );

        await Assert.That(GeneratedOutput.Messages(result)[0]).Contains("'Bs'");
    }

    [Test]
    public async Task A_computed_assignment_names_both_aliases()
    {
        var result = GeneratedOutput.Run(
            "module app; alias M = Decimal; alias D = Double; entity B { @primary id: Int; n: M; f: D; } "
                + "mutation m() { update B b where b.id == 1 set { b.n = b.f } }"
        );

        var messages = string.Join(" ", GeneratedOutput.Messages(result));

        await Assert.That(messages).Contains("is a M and this value is a D");
    }

    [Test]
    public async Task A_binding_that_a_reference_cannot_take_names_the_alias_of_the_reference()
    {
        var result = GeneratedOutput.Run(
            "module app; entity A { @primary id: Int; } alias P = A; entity B { @primary id: Int; owner: P; } "
                + "mutation m() { with w = (insert B x { x.id = 1 x.owner = 2 }) insert B b { b.id = 2 b.owner = w } }"
        );

        var messages = string.Join(" ", GeneratedOutput.Messages(result));

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM044");
        await Assert.That(messages).Contains("a reference to 'P'");
    }

    [Test]
    public async Task A_unit_of_another_module_says_nothing_of_what_a_broken_alias_left_out()
    {
        var result = GeneratedOutput.Run(
            ("schema/app.goql", "module app; alias K = Nope; entity E { @primary id: Int; x: K; }"),
            ("schema/units.goql", "module other; query q() { from e in E where e.x == 1 select e }")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM320"]);
    }

    [Test]
    public async Task A_unit_over_a_whole_entity_is_still_told_what_is_wrong_with_it()
    {
        var result = GeneratedOutput.Run(
            (
                "schema/app.goql",
                "module app; alias K = Nope; entity E { @primary id: Int; x: K; } entity G { @primary id: Int; }"
            ),
            ("schema/units.goql", "module app; query q() { from g in G where g.y == 1 select g }")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM320", "ORM011"]);
    }

    [Test]
    [Arguments("alias P = Nope; entity E extending P { @primary id: Int; }")]
    [Arguments("alias K = Nope; scalar S extending K; entity E { @primary id: Int; x: S; }")]
    [Arguments(
        "alias K = Nope; scalar S extending K; alias T = S; entity E { @primary id: Int; x: T; }"
    )]
    [Arguments(
        "alias K = Nope; scalar S extending K; trait R { x: S; } entity E extending R { @primary id: Int; }"
    )]
    public async Task An_entity_that_a_broken_alias_reaches_otherwise_says_nothing_more(
        string schema
    )
    {
        var result = GeneratedOutput.Run(
            ("schema/app.goql", $"module app; {schema}"),
            ("schema/units.goql", "module app; query q() { from e in E where e.x == 1 select e }")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM320"]);
    }

    [Test]
    [Arguments("alias A = ;", "x: A;", "from e in E where e.x == 1 select e")]
    [Arguments("alias A Int;", "x: A;", "from e in E where e.x == 1 select e")]
    [Arguments("alias A = List<>;", "x: A;", "from e in E where e.x == 1 select e")]
    [Arguments("alias A = ;", "", "from e in A select e")]
    [Arguments("alias A = ; scalar S extending A;", "x: S;", "from e in E where e.x == 1 select e")]
    public async Task What_uses_a_half_written_alias_says_nothing_more(
        string declarations,
        string member,
        string query
    )
    {
        var result = GeneratedOutput.Run(
            (
                "schema/app.goql",
                $"module app; {declarations} entity E {{ @primary id: Int; {member} }}"
            ),
            ("schema/units.goql", $"module app; query q() {{ {query} }}")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    [Arguments("query q(a: A) { from e in E select e }", "")]
    [Arguments("query q() { from e in E select e }", "extending A")]
    public async Task A_parameter_or_a_base_of_a_half_written_alias_says_nothing_more(
        string unit,
        string extending
    )
    {
        var result = GeneratedOutput.Run(
            $"module app; alias A = ; entity E {extending} {{ @primary id: Int; }} {unit}"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    [Arguments("alias A Int")]
    [Arguments("alias A Int @table(\"t\")")]
    [Arguments("alias A = List<")]
    [Arguments("alias A = Map<String")]
    [Arguments("alias A = Set<Int")]
    [Arguments("alias = Int")]
    public async Task An_unfinished_alias_leaves_the_next_declaration_whole(string alias)
    {
        var result = GeneratedOutput.Run(
            $"module app; {alias}\nentity E {{ @primary id: Int; x: Int; }} query q() {{ from e in E select e }}"
        );

        await Assert.That(GeneratedOutput.Ids(result).Distinct()).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    [Arguments("alias group = Int;", "group")]
    [Arguments("alias query = Int;", "query")]
    [Arguments("alias scalar = Int;", "scalar")]
    [Arguments("scalar group extending Int; alias G = group;", "G")]
    public async Task A_word_that_begins_a_declaration_is_a_name_inside_of_an_alias(
        string declarations,
        string type
    )
    {
        var result = GeneratedOutput.Run(
            $"module app; {declarations} entity E {{ @primary id: Int; x: {type}; }} query q() {{ from e in E select e }}"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEmpty();
    }
}
