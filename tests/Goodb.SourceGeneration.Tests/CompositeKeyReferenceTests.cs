using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>One column cannot hold a key of several members, so a reference to such an entity is a build error.</summary>
public sealed class CompositeKeyReferenceTests
{
    private const string Key = "@primary(a, b) entity K { a: Int; b: String; }";

    [Test]
    [Arguments("", "k: K;")]
    [Arguments("", "k: K?;")]
    [Arguments("@unique(k)", "k: K;")]
    [Arguments("@unique(n, k)", "k: K; n: Int;")]
    [Arguments("@check(k != other)", "k: K; other: K;")]
    public async Task A_reference_to_a_composite_key_is_a_build_error(
        string annotations,
        string members
    )
    {
        var result = Run($"{Key}\n{annotations} entity U {{ @primary id: Int; {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM165"]);
    }

    [Test]
    public async Task The_error_is_at_the_reference_and_says_what_to_declare_instead()
    {
        var source = $"{Key}\nentity U {{ @primary id: Int; owner: K?; }}";

        var diagnostic = Run(source).Diagnostics.Single();

        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("'K'");
        await Assert.That(message).Contains("'owner_a: Int?; owner_b: String?;'");
        await Assert.That(message).Contains("navigation");

        // Line 3 of the file, at the name of the target.
        await Assert.That(diagnostic.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
    }

    // The key of a junction table is made of references, each held by a value of the type of the key it refers to.
    [Test]
    [Arguments("@primary(a, b) entity J { a: A; b: A; }", "'j_a: Int; j_b: Int;'")]
    [Arguments("@primary(a, n) entity J { a: A; n: String; }", "'j_a: Int; j_n: String;'")]
    public async Task The_advice_for_a_key_of_references_names_every_part(
        string junction,
        string advice
    )
    {
        var result = Run(
            $"entity A {{ @primary id: Int; }}\n{junction}\nentity U {{ @primary id: Int; j: J; }}"
        );

        var diagnostic = result.Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM165");

        await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).Contains(advice);
    }

    [Test]
    public async Task A_reference_that_is_inherited_is_reported_once()
    {
        var result = Run(
            $$"""
            {{Key}}
            abstract entity Owned { k: K; }
            entity U extending Owned { @primary id: Int; }
            entity V extending Owned { @primary id: Int; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    [Test]
    public async Task A_key_that_is_inherited_is_composite_too()
    {
        var result = Run(
            """
            @primary(a, b)
            abstract entity Keyed { a: Int; b: Int; }
            entity K extending Keyed { c: Int; }
            entity U { @primary id: Int; k: K; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    // The collection is over the references of its elements, so the one that points to a composite key is the error.
    [Test]
    public async Task A_collection_of_an_entity_with_a_composite_key_reports_its_backlink()
    {
        var result = Run(
            """
            @primary(a, b)
            entity K { a: Int; b: Int; us: Set<U>; }
            entity U { @primary id: Int; k: K; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    [Test]
    [Arguments("query q() { from U u select u { id, k: { a } } }")]
    [Arguments("query q(n: Int) { from U u where u.k.a == n select u }")]
    [Arguments("query q() { from U u select { x = u.k.a } }")]
    [Arguments("query q() { from K k select k { a, us: { id } } }")]
    [Arguments("query q(n: Uuid) { from U u where u.k == n order by u.k select u }")]
    [Arguments("mutation m(n: Uuid) { insert U u { u.id = 1, u.k = n } returning u }")]
    [Arguments("mutation m(n: Uuid) { update U u where u.id == 1 set { u.k = n } }")]
    [Arguments(
        "mutation m() { with k = (insert K k { k.a = 1, k.b = \"x\" }) insert U u { u.id = 1, u.k = k } }"
    )]
    public async Task A_unit_over_such_a_reference_does_not_take_the_generator_down(string unit)
    {
        var result = Run(
            $$"""
            @primary(a, b)
            entity K { a: Int; b: String; us: Set<U>; }
            entity U { @primary id: Int; k: K; }
            {{unit}}
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM165");
    }

    // What the advice leads to: the members of the key as values, and elements that have a composite key themselves.
    [Test]
    [Arguments("@unique(k_a, k_b) entity U { @primary id: Int; k_a: Int; k_b: String; }")]
    [Arguments(
        "@primary(a, b) entity U { a: Int; b: Int; owner: K2; } entity K2 { @primary id: Int; us: Set<U>; }"
    )]
    public async Task What_needs_no_column_for_a_composite_key_is_accepted(string entities)
    {
        var result = Run($"{Key}\n{entities}");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // A part that refers to an entity with a composite key is held by the members of that key.
    [Test]
    [Arguments(
        "@primary(o, n) entity K { o: Inner; n: Int; } @primary(a, b) entity Inner { a: Uuid; b: String; }",
        "k: K;",
        "'k_o_a: Uuid; k_o_b: String; k_n: Int;'"
    )]
    [Arguments(
        "@primary(o, n) entity K { o: Middle; n: Int; } entity Middle { @primary id: Int; } "
            + "@primary(m, n) entity Far { m: K; n: Int; }",
        "k: Far?;",
        "'k_m_o: Int?; k_m_n: Int?; k_n: Int?;'"
    )]
    public async Task The_advice_names_the_members_of_an_inner_key(
        string entities,
        string reference,
        string advice
    )
    {
        var message = MessageOfTheReference(entities, reference);

        await Assert.That(message).Contains(advice);
    }

    [Test]
    [Arguments("entity Inner { x: Int; }", "'Inner' has no primary key")]
    [Arguments("abstract entity Inner { @primary id: Int; }", "'Inner' is no entity with a table")]
    [Arguments("", "'Inner' is no entity with a table")]
    [Arguments(
        "@primary(back, x) entity Inner { back: K; x: Int; }",
        "the key of 'K' leads back to itself"
    )]
    public async Task A_part_with_nothing_right_to_declare_says_why(string inner, string why)
    {
        var message = MessageOfTheReference(
            $"@primary(o, n) entity K {{ o: Inner; n: Int; }} {inner}",
            "k: K;"
        );

        await Assert.That(message).Contains("k_n: Int;");
        await Assert.That(message).Contains("no declaration for 'k_o");
        await Assert.That(message).Contains(why);
        await Assert.That(message).DoesNotContain("Uuid");
    }

    [Test]
    public async Task A_key_with_nothing_right_to_declare_suggests_no_member()
    {
        var message = MessageOfTheReference(
            "@primary(o, p) entity K { o: Inner; p: Inner; } entity Inner { x: Int; }",
            "k: K;"
        );

        await Assert.That(message).Contains("no value member can be suggested");
        await Assert.That(message).Contains("'k_o'");
        await Assert.That(message).Contains("'k_p'");
        await Assert.That(message).DoesNotContain("Uuid");
    }

    // Each entity of the chain doubles the values of the key, so a long one has too many to write down.
    [Test]
    [Arguments(6)]
    [Arguments(40)]
    public async Task A_key_of_too_many_values_is_not_written_out(int length)
    {
        var chain = string.Join(
            " ",
            Enumerable
                .Range(0, length)
                .Select(x => $"@primary(a, b) entity C{x} {{ a: C{x + 1}; b: C{x + 1}; }}")
        );

        var message = MessageOfTheReference(
            $"{chain} entity C{length} {{ @primary id: Int; }}",
            "k: C0;"
        );

        await Assert.That(message).Contains("more than 32 parts");
        await Assert.That(message).DoesNotContain("k_a");
    }

    // A chain of keys adds a value at each entity, and is not followed to its end.
    [Test]
    public async Task A_key_at_the_end_of_a_long_chain_is_reported()
    {
        var chain = string.Join(
            " ",
            Enumerable
                .Range(0, 100)
                .Select(x => $"@primary(a, n) entity C{x} {{ a: C{x + 1}; n: Int; }}")
        );

        var message = MessageOfTheReference(
            $"{chain} entity C100 {{ @primary id: Int; }}",
            "k: C0;"
        );

        await Assert.That(message).Contains("more than 32 parts");
    }

    // A key of one reference is refused for that, and adds no part, so only the depth bounds a chain of them.
    [Test]
    public async Task A_path_through_too_many_entities_is_not_followed()
    {
        var chain = string.Join(
            " ",
            Enumerable.Range(0, 40).Select(x => $"@primary(a) entity C{x} {{ a: C{x + 1}; }}")
        );

        var message = MessageOfTheReference(
            $"@primary(o, n) entity K {{ o: C0; n: Int; }} {chain} entity C40 {{ @primary id: Int; }}",
            "k: K;"
        );

        await Assert.That(message).Contains("goes through more than 32 entities");
        await Assert.That(message).Contains("'k_n: Int;'");
    }

    // ORM031 reports the name; the advice must not pass over it in silence.
    [Test]
    [Arguments("@primary(y, z) entity K { n: Int; }", "no value member can be suggested")]
    [Arguments("@primary(n, z) entity K { n: Int; }", "'k_n: Int;'")]
    public async Task A_part_that_is_no_member_says_why(string entity, string advice)
    {
        var message = MessageOfTheReference(entity, "k: K;");

        await Assert.That(message).Contains(advice);
        await Assert.That(message).Contains("'K' has no value or reference 'z'");
        await Assert.That(message).DoesNotContain("''");
    }

    // Every branch of the chain ends in nothing, so that only a count of the gaps can stop the walk.
    [Test]
    [Timeout(30_000)]
    public async Task A_chain_that_ends_in_no_member_is_not_walked_to_its_end(
        CancellationToken cancellation
    )
    {
        var chain = string.Join(
            " ",
            Enumerable
                .Range(0, 30)
                .Select(x => $"@primary(a, b) entity C{x} {{ a: C{x + 1}; b: C{x + 1}; }}")
        );

        var message = await Task.Run(
                () =>
                    MessageOfTheReference(
                        $"{chain} @primary(y, z) entity C30 {{ n: Int; }}",
                        "k: C0;"
                    ),
                cancellation
            )
            .WaitAsync(cancellation);

        await Assert.That(message).Contains("more than 32 parts");
    }

    // A sentence about the members to declare has no place when there are none.
    [Test]
    public async Task Nothing_is_said_of_navigation_without_a_member_to_declare()
    {
        var message = MessageOfTheReference(
            "@primary(o, p) entity K { o: Inner; p: Inner; } entity Inner { x: Int; }",
            "k: K;"
        );

        await Assert.That(message).DoesNotContain("navigation");
    }

    // A name that the entity uses already, as a member, in C# or as a column, is not suggested for another.
    [Test]
    [Arguments("k_a: Int;")]
    [Arguments("kA: Int;")]
    [Arguments("@column(\"k_a\") z: Int;")]
    [Arguments("@column(\"K_A\") z: Int;")]
    [Arguments("k_a: Set<U>;")]
    public async Task A_name_that_is_taken_is_not_suggested(string member)
    {
        var message = MessageOfTheReference(
            "@primary(a, b) entity K { a: Int; b: Int; }",
            $"k: K; {member}"
        );

        await Assert.That(message).Contains("such as 'k_b: Int;'");
        await Assert.That(message).DoesNotContain("k_a: Int");
        await Assert.That(message).Contains("for 'k_a', since 'U' already uses that name");
    }

    // The member 'id' of the key would take the column of the reference, which is removed to declare it.
    [Test]
    public async Task The_column_of_the_reference_itself_is_free()
    {
        var message = MessageOfTheReference(
            "@primary(id, b) entity K { id: Int; b: Int; }",
            "k: K;"
        );

        await Assert.That(message).Contains("such as 'k_id: Int; k_b: Int;'");
    }

    // What is declared instead of an inherited reference is inherited too.
    [Test]
    public async Task A_name_of_an_entity_that_inherits_the_reference_is_not_suggested()
    {
        var result = Run(
            "@primary(a, b) entity K { a: Int; b: Int; } abstract entity H { k: K; } "
                + "entity E extending H { @primary id: Int; } "
                + "entity U extending H { @primary id: Int; k_a: Int; }"
        );

        var message = result
            .Diagnostics.Single(x => x.Id == "ORM165")
            .GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("for 'k_a', since 'U' already uses that name");
    }

    [Test]
    public async Task A_name_that_no_generated_type_takes_is_not_suggested()
    {
        var result = Run(
            "@primary(type, b) entity K { type: Int; b: Int; } entity U { @primary id: Int; get: K; }"
        );

        var message = result
            .Diagnostics.Single(x => x.Id == "ORM165")
            .GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("such as 'get_b: Int;'");
        await Assert.That(message).Contains("for 'get_type', since no generated type can have");
    }

    [Test]
    public async Task Two_parts_of_a_key_that_come_to_one_name_are_not_suggested_twice()
    {
        var message = MessageOfTheReference(
            "@primary(a_b, a) entity K { a_b: Int; a: Inner; } "
                + "@primary(b, c) entity Inner { b: Int; c: Int; }",
            "k: K;"
        );

        await Assert.That(message).Contains("such as 'k_a_b: Int; k_a_c: Int;'");
        await Assert.That(message).Contains("since another part of the key comes to that name");
    }

    // The diagnostic of the reference 'k' of 'U'; the entities of the key have diagnostics of their own.
    private static string MessageOfTheReference(string entities, string reference)
    {
        var result = Run($"{entities}\nentity U {{ @primary id: Int; {reference} }}");

        return result
            .Diagnostics.Where(x => x.Id == "ORM165")
            .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            .Single(x => x.StartsWith("Reference 'k'", StringComparison.Ordinal));
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
