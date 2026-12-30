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
        "entity K { a: Int; b: String; us: Set<U>(owner: k); rules { primary(a, b) } }";

    private const string Referring = "entity U { id: Int @primary; k: K; other: K?; n: Int }";

    [Test]
    [Arguments("", "k: K;")]
    [Arguments("", "k: K?;")]
    [Arguments("", "k: K @unique;")]
    [Arguments("unique(n, k);", "k: K; n: Int;")]
    [Arguments("primary(k, n);", "k: K; n: Int;")]
    public async Task A_reference_to_a_composite_key_is_accepted(string rules, string members)
    {
        var key = rules.StartsWith("primary", StringComparison.Ordinal) ? "" : "id: Int @primary; ";
        var block = string.IsNullOrEmpty(rules) ? "" : $" rules {{ {rules} }}";

        var result = Run(
            $"entity K {{ a: Int; b: String; rules {{ primary(a, b) }} }}\nentity U {{ {key}{members}{block} }}"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from u in U select { x = u.k } }")]
    [Arguments("query q() { from u in U select u { id; k: { a; b } } }")]
    [Arguments("query q(n: Int) { from u in U where u.k.a == n select u }")]
    [Arguments("query q(k: K) { from u in U where u.k == k order by u.k select u }")]
    [Arguments("query q(k: optional K) { from u in U where u.k == k when k select u }")]
    [Arguments("query q() { from u in U where u.other is null || u.k != u.other select u }")]
    [Arguments("query q() { from k in K select k { a; us: { id } } }")]
    [Arguments("mutation m(k: K) { insert U u { u.id = 1; u.k = k; u.n = 1 } returning u }")]
    [Arguments("mutation m(k: K) { update U u where u.id == 1 set { u.k = k; u.other = u.k } }")]
    [Arguments(
        "mutation m() { with k = (insert K x { x.a = 1; x.b = \"x\" }); insert U u { u.id = 1; u.k = k; u.n = 1 } }"
    )]
    public async Task A_unit_over_a_composite_reference_is_accepted(string unit)
    {
        var result = Run($"{Key}\n{Referring}\n{unit}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q(n: Int) { from u in U where; u.k == n select u }", "ORM634")]
    [Arguments("query q(k: K) { from u in U where u.k < k select u }", "ORM342")]
    [Arguments("query q(k: K) { from u in U where; u.n == k select u }", "ORM634")]
    [Arguments("query q() { from u in U where; u.k == u.k.a select u }", "ORM634")]
    [Arguments("query q() { from u in U where u.k + 1 == 2 select u }", "ORM342")]
    public async Task A_key_where_one_value_is_expected_is_a_build_error(string unit, string id)
    {
        var result = Run($"{Key}\n{Referring}\n{unit}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains(id);
    }

    // A query without 'from' has no entity of its own, and its parameters are typed all the same.
    [Test]
    public async Task A_query_of_calls_types_a_parameter_that_holds_a_key()
    {
        const string Schema = """
            module app
            function f(value: Int): Int = "public.f"
            entity K { a: Int; b: Int; rules { primary(a, b) } }
            entity P { id: Int @primary }
            entity Bare { label: String }
            """;

        const string Units = "query q(k: K, p: P, n: Int) { select f(n) }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        await Assert
            .That(
                Filled
                    .Diagnostics(Schema, "query q(b: Bare, n: Int) { select f(n) }")
                    .Select(x => x.ToString())
            )
            .IsEquivalentTo(["ORM633 Parameter 'b': 'Bare' has no primary key"]);
    }

    [Test]
    [Arguments("entity K { a: Int; k_key: Int; rules { primary(a, k_key) } }", "ORM115")]
    [Arguments("entity K { a: Int; b: Int; k_key: Int; rules { primary(a, b) } }", "")]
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
            $"{Key}\n{Referring}\nentity Other {{ a: Int; b: String; rules {{ primary(a, b); }} }}\n"
                + "mutation m(k: Other) { update U u where u.id == 1 set { u.k = k } }"
        );

        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task A_parameter_is_typed_by_any_entity_with_a_primary_key()
    {
        var result = Run(
            "entity A { id: Int @primary }\nquery q(a: A) { from x in A where x.id == 1 select x }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_check_does_not_take_a_composite_reference()
    {
        var result = Run(
            $"{Key}\nentity U {{ id: Int @primary; k: K; other: K; rules {{ check(k != other); }} }}"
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

    // By its column: `k` owns `k_a` and `k_b` in SQL, so a member claiming `k_a` collides (ORM013).
    [Test]
    [Arguments("x: Int @column(\"k_a\");", "ORM013")]
    [Arguments("k_a: Int;", "ORM013")]
    public async Task Two_columns_of_one_name_collide(string member, string expected)
    {
        var result = Run($"{Key}\nentity U {{ id: Int @primary; k: K; {member} }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains(expected);
    }

    [Test]
    [Arguments("entity K { a: K; n: Int; rules { primary(a, n) } }")]
    [Arguments(
        "entity K { a: L; n: Int; rules { primary(a, n) } }\nentity L { k: K; n: Int; rules { primary(k, n) } }"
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
    [Arguments("entity Inner { x: Int }", "without a primary key")]
    [Arguments("", "without a primary key")]
    public async Task A_key_with_a_part_that_leads_to_no_key_cannot_be_held(
        string inner,
        string why
    )
    {
        var result = Run(
            $"entity K {{ o: Inner; n: Int; rules {{ primary(o, n) }} }} {inner}\nentity U {{ id: Int @primary; k: K; }}"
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
                .Select(x => $"entity C{x} {{ n: C{x + 1}; v: Int; rules {{ primary(n, v) }} }}")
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
                .Select(x =>
                    $"entity C{x} {{ a: C{x + 1}; b: C{x + 1}; rules {{ primary(a, b) }} }}"
                )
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
            module app
            entity K { at: DateTime; local: LocalDateTime; rules { primary(at, local) } }
            entity U { id: Int @primary; k: K?; other: K? }
            """;

        const string Units =
            "mutation m(k: K) { update U u where u.id == 1 set { u.k = k; u.other = k } } "
            + "query q(k: optional K) { from u in U where u.k == k when k select u }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    // The unit is of a module that has a 'K' of its own, and the row is of another module.
    [Test]
    [Arguments(
        "mutation m(k: K) { update U u where u.id == 1 set { u.k = k } }",
        "Cannot assign key 'k'"
    )]
    [Arguments("query q(k: K) { from u in U where; u.k == k select u }", "Cannot compare key")]
    public async Task A_key_of_the_entity_of_that_name_in_another_module_is_not_taken(
        string unit,
        string expected
    )
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/one.goql",
                    "module one\nentity K { a: Int; b: Int; rules { primary(a, b) } }\nentity U { id: Int @primary; k: K }"
                ),
                new TestAdditionalText(
                    "schema/two.goql",
                    "module two\nentity K { a: Int; b: Int; rules { primary(a, b) } }\n" + unit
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
            "entity K { a: Int; b: Int; rules { primary(a, b) } }\nentity KKey { id: Int @primary }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM343"]);
    }

    // A reference inside a composite key is itself a typed key: compare by key with 'p: P', or by part with '.id'.
    [Test]
    public async Task A_part_that_refers_to_a_key_of_one_member_is_compared_by_key_or_by_part()
    {
        const string Schema =
            "entity P { id: Int @primary }\nentity K { p: P; n: Int; rules { primary(p, n) } }\n"
            + "entity U { id: Int @primary; k: K }\n";

        var byKey = Run(Schema + "query q(p: P) { from u in U where; u.k.p == p select u }");
        var named = Run(Schema + "query q(p: Int) { from u in U where u.k.p.id == p select u }");
        var plain = Run(Schema + "query q(p: Int) { from u in U where; u.k.p == p select u }");

        await Assert.That(byKey.Diagnostics).IsEmpty();
        await Assert.That(named.Diagnostics).IsEmpty();
        await Assert.That(plain.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM634"]);
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
