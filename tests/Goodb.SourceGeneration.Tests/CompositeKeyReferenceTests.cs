using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A reference to an entity with a composite key is held by one column for each part (040): what still cannot be held,
/// or is written where one value is expected, is a build error.
/// </summary>
public sealed class CompositeKeyReferenceTests
{
    private const string Key =
        "@primary(a, b) entity K { a: Int; b: String; us: Set<U>(owner: k); }";

    private const string Referring = "entity U { id: Int @primary; k: K; other: K?; n: Int; }";

    [Test]
    [Arguments("", "k: K;")]
    [Arguments("", "k: K?;")]
    [Arguments("@unique(k)", "k: K;")]
    [Arguments("@unique(n, k)", "k: K; n: Int;")]
    [Arguments("@primary(k, n)", "k: K; n: Int;")]
    public async Task A_reference_to_a_composite_key_is_accepted(string annotations, string members)
    {
        var key = annotations.StartsWith("@primary", StringComparison.Ordinal)
            ? ""
            : "id: Int @primary; ";

        var result = Run(
            $"@primary(a, b) entity K {{ a: Int; b: String; }}\n{annotations} entity U {{ {key}{members} }}"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from u in U select u { id, k: { a, b } } }")]
    [Arguments("query q(n: Int) { from u in U where u.k.a == n select u }")]
    [Arguments("query q(k: K) { from u in U where u.k == k order by u.k select u }")]
    [Arguments("query q(k: optional K) { from u in U where u.k == k when k select u }")]
    [Arguments("query q() { from u in U where u.other is null || u.k != u.other select u }")]
    [Arguments("query q() { from k in K select k { a, us: { id } } }")]
    [Arguments("mutation m(k: K) { insert U u { u.id = 1, u.k = k, u.n = 1 } returning u }")]
    [Arguments("mutation m(k: K) { update U u where u.id == 1 set { u.k = k, u.other = u.k } }")]
    [Arguments(
        "mutation m() { with k = (insert K x { x.a = 1, x.b = \"x\" }) insert U u { u.id = 1, u.k = k, u.n = 1 } }"
    )]
    public async Task A_unit_over_a_composite_reference_is_accepted(string unit)
    {
        var result = Run($"{Key}\n{Referring}\n{unit}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from u in U select { x = u.k } }")]
    [Arguments("query q(n: Int) { from u in U where u.k == n select u }")]
    [Arguments("query q(k: K) { from u in U where u.k < k select u }")]
    [Arguments("query q(k: K) { from u in U where u.n == k select u }")]
    [Arguments("query q() { from u in U where u.k == u.k.a select u }")]
    [Arguments("query q() { from u in U where u.k + 1 == 2 select u }")]
    public async Task A_key_where_one_value_is_expected_is_a_build_error(string unit)
    {
        var result = Run($"{Key}\n{Referring}\n{unit}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM342");
    }

    // A query without 'from' has no entity of its own, and its parameters are typed all the same.
    [Test]
    public async Task A_query_of_calls_types_a_parameter_that_holds_a_key()
    {
        const string Schema = """
            module app;
            function f(value: Int): Int = "public.f";
            @primary(a, b) entity K { a: Int; b: Int; }
            entity P { id: Int @primary; }
            """;

        const string Units = "query q(k: K, n: Int) { select f(n) }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        await Assert
            .That(
                Filled
                    .Diagnostics(Schema, "query q(p: P, n: Int) { select f(n) }")
                    .Select(x => x.ToString())
            )
            .IsEquivalentTo([
                "ORM553 Parameter 'p' has the entity 'P' for its type, and only an entity with a composite key is the "
                    + "type of a parameter; the key of 'P' is 'id' alone, so write its type, 'Int'",
            ]);
    }

    [Test]
    [Arguments("@primary(a, k_key) entity K { a: Int; k_key: Int; }", "ORM115")]
    [Arguments("@primary(a, b) entity K { a: Int; b: Int; k_key: Int; }", "")]
    public async Task A_part_of_a_key_cannot_have_the_name_of_its_type(string entity, string ids)
    {
        var result = Run(entity);

        await Assert.That(string.Join(",", result.Diagnostics.Select(x => x.Id))).IsEqualTo(ids);
    }

    // A parameter has no members, so it is not told to name one.
    [Test]
    public async Task A_parameter_where_one_value_is_expected_is_not_told_to_name_a_part()
    {
        var result = Run(
            $"{Key}\n{Referring}\nquery q(k: K) {{ from u in U where u.n == k.a select u }}"
        );

        await Assert
            .That(result.Diagnostics.Single().GetMessage(CultureInfo.InvariantCulture))
            .Contains("take the part as a parameter of its own");
    }

    [Test]
    public async Task A_key_of_another_entity_is_not_taken()
    {
        var result = Run(
            $"{Key}\n{Referring}\n@primary(a, b) entity Other {{ a: Int; b: String; }}\n"
                + "mutation m(k: Other) { update U u where u.id == 1 set { u.k = k } }"
        );

        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task A_parameter_is_typed_by_an_entity_with_a_composite_key_only()
    {
        var result = Run(
            "entity A { id: Int @primary; }\nquery q(a: A) { from x in A where x.id == 1 select x }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM553"]);
    }

    [Test]
    public async Task A_check_does_not_take_a_composite_reference()
    {
        var result = Run(
            $"{Key}\n@check(k != other) entity U {{ id: Int @primary; k: K; other: K; }}"
        );

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM342"]);
    }

    [Test]
    public async Task A_column_name_does_not_stand_for_several_columns()
    {
        var result = Run($"{Key}\nentity U {{ id: Int @primary; k: K @column(\"x\"); }}");

        var diagnostic = result.Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM341");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("2 columns");

        // Line 3 of the file, at the name of the target.
        await Assert.That(diagnostic.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
    }

    // By its column, or by the property of its column in C#.
    [Test]
    [Arguments("x: Int @column(\"k_a\");", "ORM013")]
    [Arguments("k_a: Int;", "ORM028")]
    public async Task Two_columns_of_one_name_collide(string member, string expected)
    {
        var result = Run($"{Key}\nentity U {{ id: Int @primary; k: K; {member} }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains(expected);
    }

    [Test]
    [Arguments("@primary(a, n) entity K { a: K; n: Int; }")]
    [Arguments(
        "@primary(a, n) entity K { a: L; n: Int; }\n@primary(k, n) entity L { k: K; n: Int; }"
    )]
    public async Task A_key_that_leads_back_to_itself_is_a_build_error(string entities)
    {
        var result = Run($"{entities}\nentity U {{ id: Int @primary; k: K; }}");

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM340"]);
    }

    [Test]
    [Arguments("entity Inner { x: Int; }", "without a primary key")]
    [Arguments("", "without a primary key")]
    public async Task A_key_with_a_part_that_leads_to_no_key_cannot_be_held(
        string inner,
        string why
    )
    {
        var result = Run(
            $"@primary(o, n) entity K {{ o: Inner; n: Int; }} {inner}\nentity U {{ id: Int @primary; k: K; }}"
        );

        var message = result
            .Diagnostics.Single(x => x.Id == "ORM165")
            .GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains(why);
    }

    // Each level is resolved once: twice at each would be a million times here, and the build would not end.
    [Test]
    [Timeout(30_000)]
    public async Task A_deep_key_is_resolved_in_time(CancellationToken token)
    {
        const int Length = 20;

        var chain = string.Join(
            " ",
            Enumerable
                .Range(0, Length)
                .Select(x => $"@primary(n, v) entity C{x} {{ n: C{x + 1}; v: Int; }}")
        );

        var result = await Task.Run(
                () =>
                    Run(
                        $"{chain} entity C{Length} {{ id: Int @primary; }} entity U {{ id: Int @primary; k: C0; }}"
                    ),
                token
            )
            .WaitAsync(token);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // Each entity of the chain doubles the values of the key, so a long one has too many columns, which is found without
    // walking all of them.
    [Test]
    [Timeout(30_000)]
    [Arguments(6)]
    [Arguments(40)]
    public async Task A_key_of_too_many_columns_cannot_be_held(int length, CancellationToken token)
    {
        var chain = string.Join(
            " ",
            Enumerable
                .Range(0, length)
                .Select(x => $"@primary(a, b) entity C{x} {{ a: C{x + 1}; b: C{x + 1}; }}")
        );

        var result = await Task.Run(
                () =>
                    Run(
                        $"{chain} entity C{length} {{ id: Int @primary; }} entity U {{ id: Int @primary; k: C0; }}"
                    ),
                token
            )
            .WaitAsync(token);

        await Assert
            .That(
                result
                    .Diagnostics.Where(x => x.Id == "ORM165")
                    .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
                    .Any(x => x.Contains("more than 32 columns", StringComparison.Ordinal))
            )
            .IsTrue();
    }

    // Each value of a key is checked before the first statement of a mutation, and bound by the one that writes it.
    [Test]
    public async Task A_key_with_date_and_time_parts_compiles()
    {
        const string Schema = """
            module app;
            @primary(at, local) entity K { at: DateTime; local: LocalDateTime; }
            entity U { id: Int @primary; k: K?; other: K?; }
            """;

        const string Units =
            "mutation m(k: K) { update U u where u.id == 1 set { u.k = k, u.other = k } } "
            + "query q(k: optional K) { from u in U where u.k == k when k select u }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    // The unit is of a module that has a 'K' of its own, and the row is of another module.
    [Test]
    [Arguments(
        "mutation m(k: K) { update U u where u.id == 1 set { u.k = k } }",
        "takes a key of 'K'"
    )]
    [Arguments(
        "query q(k: K) { from u in U where u.k == k select u }",
        "with a key of the same entity"
    )]
    public async Task A_key_of_the_entity_of_that_name_in_another_module_is_not_taken(
        string unit,
        string expected
    )
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/one.goql",
                    "module one;\n@primary(a, b) entity K { a: Int; b: Int; }\nentity U { id: Int @primary; k: K; }"
                ),
                new TestAdditionalText(
                    "schema/two.goql",
                    "module two;\n@primary(a, b) entity K { a: Int; b: Int; }\n" + unit
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var messages = result
            .Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            .ToList();

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains(expected);
    }

    [Test]
    public async Task An_entity_cannot_take_the_name_of_a_key_type()
    {
        var result = Run(
            "@primary(a, b) entity K { a: Int; b: Int; }\nentity KKey { id: Int @primary; }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM343"]);
    }

    // As 'u.k' is not, of an entity with a key of one member.
    [Test]
    public async Task A_part_that_refers_to_a_key_of_one_member_is_compared_with_a_value_of_that_key()
    {
        const string Schema =
            "entity P { id: Int @primary; }\n@primary(p, n) entity K { p: P; n: Int; }\n"
            + "entity U { id: Int @primary; k: K; }\n";

        var whole = Run(Schema + "query q(p: Int) { from u in U where u.k.p == p select u }");
        var named = Run(Schema + "query q(p: Int) { from u in U where u.k.p.id == p select u }");

        await Assert.That(whole.Diagnostics).IsEmpty();
        await Assert.That(named.Diagnostics).IsEmpty();
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
