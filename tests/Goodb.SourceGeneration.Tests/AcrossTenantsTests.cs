using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>#419: a rule that is meant for all tenants says so with <c>across_tenants: true</c> (118).</summary>
public sealed class AcrossTenantsTests
{
    private const string Session = "module app\nsession tenant_id: Uuid\n";

    private const string Word = ", across_tenants: true";

    private const string Policy = "postgres::policy(tenant_id == session.tenant_id)";

    private const string RoleAlone =
        "postgres::policy(tenant_id == session.tenant_id, to: \"clerk\", name: \"of_clerk\")";

    private const string Beside = "unique(slug, room)";

    private static System.Globalization.CultureInfo Invariant =>
        System.Globalization.CultureInfo.InvariantCulture;

    [Test]
    [Arguments("unique(code, room{0})")]
    [Arguments("unique(code, distinct_nulls: true{0})")]
    [Arguments("unique(note, distinct_nulls: false{0})")]
    [Arguments("unique(code, where: room > 0{0})")]
    [Arguments("unique(code, where: \"room > 0\", language: \"sql\", name: \"one\"{0})")]
    [Arguments("unique(fold(code){0})")]
    [Arguments("unique(short{0})")]
    [Arguments("postgres::no_overlap(starts, ends, per: room{0})")]
    [Arguments("postgres::no_overlap(starts, ends{0})")]
    public async Task It_silences_the_rule_that_has_it_and_no_other(string rule)
    {
        var without = string.Format(Invariant, rule, string.Empty);
        var with = string.Format(Invariant, rule, Word);

        await Assert.That(Told(Shop($"{Policy}; {without}"))).IsEquivalentTo([$"ORM361 {without}"]);
        await Assert.That(Told(Shop($"{Policy}; {with}"))).IsEmpty();

        await Assert
            .That(Told(Shop($"{Policy}; {with}; {Beside}")))
            .IsEquivalentTo([$"ORM361 {Beside}"]);
    }

    [Test]
    [Arguments("unique(code, room{0})")]
    [Arguments("unique(code, where: room > 0{0})")]
    [Arguments("unique(note, distinct_nulls: false{0})")]
    [Arguments("unique(short{0})")]
    [Arguments("postgres::no_overlap(starts, ends, per: room{0})")]
    public async Task What_is_generated_is_the_same_with_it_and_without_it(string rule)
    {
        var without = Run(Shop($"{Policy}; {string.Format(Invariant, rule, string.Empty)}"));
        var with = Run(Shop($"{Policy}; {string.Format(Invariant, rule, Word)}"));

        await Assert.That(GeneratedOutput.Sources(with)).Contains("class Shop");

        await Assert
            .That(GeneratedOutput.Sources(with))
            .IsEqualTo(GeneratedOutput.Sources(without));
    }

    // Without the word a rule over one member is written on that member.
    [Test]
    public async Task Over_one_member_it_is_what_the_member_says_alone()
    {
        var onMember = Shop(Policy)
            .Replace("slug: String", "slug: String @unique", System.StringComparison.Ordinal);

        var inRules = Shop($"{Policy}; unique(slug{Word})");

        await Assert.That(Run(onMember).Diagnostics.Single().Id).IsEqualTo("ORM361");
        await Assert.That(Told(inRules)).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(Run(inRules)))
            .IsEqualTo(GeneratedOutput.Sources(Run(onMember)));
    }

    [Test]
    public async Task Matched_by_names_the_rule_that_has_it()
    {
        const string unit =
            "\nmutation save(id: Int, tenant: Uuid, code: String) { insert Shop s matched by s.code "
            + "{ s.id = id; s.tenant_id = tenant; s.code = code; s.slug = code; s.room = 1; s.starts = now(); } "
            + "else update { s.room = 2 } }";

        var result = Run(Shop($"{Policy}; unique(code{Word})") + unit);

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();
        await Assert.That(GeneratedOutput.Sources(result)).Contains("ON CONFLICT (\"code\")");
    }

    [Test]
    [Arguments("", "unique(code, room{0})", "'unique' says nothing in 'Shop', which has no policy")]
    [Arguments("", "unique(code, where: room > 0{0})", "'unique' says nothing in 'Shop'")]
    [Arguments("", "unique(short{0})", "'unique' says nothing in 'Shop'")]
    [Arguments(
        "",
        "postgres::no_overlap(starts, ends, per: room{0})",
        "'postgres::no_overlap' says nothing in 'Shop'"
    )]
    [Arguments(
        Policy + ";",
        "unique(tenant_id, code{0})",
        "in 'Shop', as the rule has 'tenant_id', which its policy compares; take it away"
    )]
    [Arguments(
        Policy + ";",
        "postgres::no_overlap(starts, ends, per: (tenant_id, room){0})",
        "as the rule has 'tenant_id'"
    )]
    public async Task Where_it_silences_nothing_it_is_an_error(
        string policy,
        string rule,
        string said
    )
    {
        var written = string.Format(Invariant, rule, Word);
        var schema = Shop($"{policy} {written}");
        var found = Run(schema).Diagnostics.Single();

        await Assert.That(found.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(Told(schema)).IsEquivalentTo([$"ORM706 {written}"]);
        await Assert.That(found.GetMessage(Invariant)).Contains(said);
        await Assert.That(Told(Shop($"{policy} {string.Format(Invariant, rule, "")}"))).IsEmpty();
    }

    // No member of it tells the tenants apart, so what it says is what ORM361 would be told of.
    [Test]
    public async Task A_policy_that_compares_no_member_leaves_it_something_to_say()
    {
        const string policy = "postgres::policy(tenant_id == session.tenant_id || room == 1)";

        await Assert
            .That(Told(Shop($"{policy}; unique(tenant_id, code)")))
            .IsEquivalentTo(["ORM361 unique(tenant_id, code)"]);

        await Assert.That(Told(Shop($"{policy}; unique(tenant_id, code{Word})"))).IsEmpty();
    }

    [Test]
    public async Task A_materialized_view_has_no_policy()
    {
        var schema =
            Shop("").Replace(" rules {  }", string.Empty, System.StringComparison.Ordinal)
            + "\n@materialized view Codes { from s in Shop select { s.id; s.code } "
            + $"rules {{ primary(id); unique(code{Word}) }} }}";

        var found = Run(schema).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM706");
        await Assert.That(found.GetMessage(Invariant)).Contains("'Codes', which has no policy");
    }

    [Test]
    [Arguments("unique(code, across_tenants: false)")]
    [Arguments("unique(code, across_tenants: \"true\")")]
    [Arguments("unique(code, where: room > 0, across_tenants: false)")]
    [Arguments("postgres::no_overlap(starts, ends, across_tenants: false)")]
    public async Task Only_true_is_taken(string rule)
    {
        var found = Run(Shop($"{Policy}; {rule}")).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM109");

        await Assert
            .That(found.GetMessage(Invariant))
            .Contains("'across_tenants:' takes true alone; leave it out");
    }

    [Test]
    [Arguments("index(code, room{0})")]
    [Arguments("postgres::index(code, room{0})")]
    [Arguments("check(room > 0{0})")]
    [Arguments("primary(tenant_id, id{0})")]
    public async Task No_other_rule_takes_it(string rule)
    {
        var found = Run(Shop($"{Policy}; {string.Format(Invariant, rule, Word)}")).Diagnostics;

        await Assert.That(found.Select(x => x.Id)).Contains("ORM109");

        await Assert
            .That(found.Single(x => x.Id == "ORM109").GetMessage(Invariant))
            .Contains("there is no argument 'across_tenants:'");
    }

    [Test]
    public async Task A_scalar_does_not_take_it()
    {
        var found = Run(
            Shop(Policy) + $"\nscalar Email extending String @unique({Word.TrimStart(',', ' ')})"
        )
            .Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM109");
        await Assert.That(found.GetMessage(Invariant)).Contains("in the 'rules' of an entity");
    }

    // ORM624 and the error of a scalar would show a rule that is refused for its value.
    [Test]
    [Arguments("false")]
    [Arguments("\"true\"")]
    public async Task Another_value_is_refused_before_the_place_is(string value)
    {
        var unique = $"@unique(across_tenants: {value})";

        var onMember = Shop(Policy)
            .Replace("slug: String", $"slug: String {unique}", System.StringComparison.Ordinal);

        var onScalar = Shop(Policy) + $"\nscalar Email extending String {unique}";

        foreach (var schema in new[] { onMember, onScalar })
        {
            var found = Run(schema).Diagnostics.Single();

            await Assert.That(found.Id).IsEqualTo("ORM109");

            await Assert
                .That(found.GetMessage(Invariant))
                .Contains("'across_tenants:' takes true alone; leave it out");
        }
    }

    [Test]
    public async Task On_a_member_it_is_told_to_go_to_the_rules()
    {
        var found = Run(
            Shop(Policy)
                .Replace(
                    "slug: String",
                    "slug: String @unique(across_tenants: true)",
                    System.StringComparison.Ordinal
                )
        )
            .Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM624");

        await Assert
            .That(found.GetMessage(Invariant))
            .Contains("unique(slug, across_tenants: true)");
    }

    [Test]
    [Arguments(
        "postgres::no_overlap(starts, ends, per: room)",
        "add 'tenant_id' to the 'per:' of the rule, or 'across_tenants: true' to the rule if it is meant for all tenants"
    )]
    [Arguments(
        "unique(code, room)",
        "add 'tenant_id' to the rule, or 'across_tenants: true' if it is meant for all tenants"
    )]
    [Arguments(
        "@unique",
        "write 'unique(tenant_id, slug)' in 'rules' in place of '@unique', or 'unique(slug, across_tenants: true)' if it is "
            + "meant for all tenants"
    )]
    // What the annotation says besides is not lost on the way.
    [Arguments(
        "@unique(name: \"one_slug\")",
        "write 'unique(tenant_id, slug, name: \"one_slug\")' in 'rules' in place of '@unique', or "
            + "'unique(slug, across_tenants: true, name: \"one_slug\")' if it is meant for all tenants"
    )]
    public async Task The_warning_shows_both_ways(string rule, string said)
    {
        var schema = rule.StartsWith('@')
            ? Shop(Policy)
                .Replace("slug: String", $"slug: String {rule}", System.StringComparison.Ordinal)
            : Shop($"{Policy}; {rule}");

        await Assert.That(Run(schema).Diagnostics.Single().GetMessage(Invariant)).EndsWith(said);
    }

    // A member has the unique of its scalar, whatever the entity has in its rules.
    [Test]
    public async Task The_unique_of_a_scalar_is_told_to_come_off_it()
    {
        const string unique = "@unique";
        const string rule = $"; unique(note{Word})";

        foreach (var schema in new[] { Noted(unique, ""), Noted(unique, rule) })
        {
            await Assert.That(Told(schema)).IsEquivalentTo(["ORM361 unique"]);

            await Assert
                .That(Run(schema).Diagnostics.Single().GetMessage(Invariant))
                .EndsWith(
                    "take '@unique' off the scalar 'Note'; then, in each entity, write 'unique(tenant_id, note)' in 'rules', "
                        + "or 'unique(note, across_tenants: true)' if it is meant for all tenants"
                );
        }

        await Assert.That(Told(Noted("", rule))).IsEmpty();
    }

    [Test]
    public async Task The_unique_that_a_member_of_a_scalar_has_itself_is_not_of_the_scalar()
    {
        var schema = Noted("", "")
            .Replace("note: Note?", "note: Note? @unique", System.StringComparison.Ordinal);

        await Assert.That(Told(schema)).IsEquivalentTo(["ORM361 unique"]);

        await Assert
            .That(Run(schema).Diagnostics.Single().GetMessage(Invariant))
            .DoesNotContain("off the scalar");
    }

    // The rule, the policy or both are of a trait or of an abstract entity, in the same file or in another one.
    [Test]
    [Arguments("trait")]
    [Arguments("abstract entity")]
    public async Task The_entity_that_has_the_table_decides(string template)
    {
        var rule = $"unique(code{Word})";

        var ofBoth =
            $"{template} Coded {{ tenant_id: Uuid; code: String; rules {{ {Policy}; {rule} }} }}\n"
            + "entity A extending Coded { id: Int @primary }";

        var ofThePolicy =
            $"{template} Held {{ tenant_id: Uuid; rules {{ {Policy} }} }}\n"
            + $"entity A extending Held {{ id: Int @primary; code: String; rules {{ {rule} }} }}";

        var ofTheRule =
            $"{template} Coded {{ code: String; rules {{ {rule} }} }}\n"
            + $"entity A extending Coded {{ id: Int @primary; tenant_id: Uuid; rules {{ {Policy} }} }}";

        foreach (var schema in new[] { ofBoth, ofThePolicy, ofTheRule })
        {
            await Assert.That(Told(Session + schema)).IsEmpty().Because(schema);
        }
    }

    [Test]
    public async Task An_entity_without_a_policy_that_inherits_it_is_told_where_it_was_written()
    {
        var result = GeneratedOutput.Run(
            (
                "schema/coded.goql",
                $"{Session}trait Coded {{ code: String\nrules {{ unique(code{Word}) }} }}"
            ),
            (
                "schema/app.goql",
                "module app\n"
                    + $"entity A extending Coded {{ id: Int @primary; tenant_id: Uuid; rules {{ {Policy} }} }}\n"
                    + "entity B extending Coded { id: Int @primary }"
            )
        );

        var found = result.Diagnostics.Single();
        var place = found.Location.GetLineSpan();

        await Assert.That(found.Id).IsEqualTo("ORM706");
        await Assert.That(found.GetMessage(Invariant)).Contains("'B', which has no policy");
        await Assert.That(place.Path).IsEqualTo("schema/coded.goql");
        await Assert.That(place.StartLinePosition.Line).IsEqualTo(3);
    }

    [Test]
    public async Task Entities_that_inherit_it_are_told_once_for_each_reason()
    {
        const string rule = $"unique(tenant_id, code{Word})";

        var schema =
            $"{Session}trait Coded {{ tenant_id: Uuid; code: String; rules {{ {rule} }} }}\n"
            + "entity A extending Coded { id: Int @primary }\n"
            + "entity B extending Coded { id: Int @primary }\n"
            + $"entity C extending Coded {{ id: Int @primary; rules {{ {Policy} }} }}\n"
            + $"entity D extending Coded {{ id: Int @primary; rules {{ {Policy} }} }}";

        var messages = Run(schema).Diagnostics.Select(x => x.GetMessage(Invariant)).ToArray();

        await Assert.That(Told(schema)).IsEquivalentTo([$"ORM706 {rule}", $"ORM706 {rule}"]);
        await Assert.That(messages.Count(x => x.Contains("'A', which has no policy"))).IsEqualTo(1);
        await Assert.That(messages.Count(x => x.Contains("'C', as the rule has"))).IsEqualTo(1);
    }

    [Test]
    public async Task What_nobody_inherits_is_not_judged()
    {
        await Assert
            .That(
                Told(
                    $"{Session}trait Coded {{ code: String; rules {{ unique(code{Word}) }} }}\n"
                        + "entity A { id: Int @primary }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_policy_of_a_role_alone_leaves_it_something_to_say()
    {
        const string policies =
            $"postgres::policy(room <= 1 && session.tenant_id == session.tenant_id); {RoleAlone}";

        await Assert
            .That(Told(Shop($"{policies}; unique(tenant_id, code)")))
            .IsEquivalentTo(["ORM361 unique(tenant_id, code)"]);

        await Assert.That(Told(Shop($"{policies}; unique(tenant_id, code{Word})"))).IsEmpty();
    }

    // Each diagnostic with the text of the rule that it stands at.
    private static string[] Told(string schema) =>
        [
            .. Run(schema)
                .Diagnostics.Select(x =>
                {
                    var rest = schema[x.Location.SourceSpan.Start..];

                    var prefix = schema[..x.Location.SourceSpan.Start]
                        .EndsWith("postgres::", System.StringComparison.Ordinal)
                        ? "postgres::"
                        : string.Empty;

                    return $"{x.Id} {prefix}{rest[..rest.IndexOfAny([';', '}'])].TrimEnd()}";
                }),
        ];

    private static GeneratorDriverRunResult Run(string schema) =>
        GeneratorTestHarness
            .CreateDriver(
                new System.Collections.Generic.Dictionary<string, string>
                {
                    [TestOptionsProvider.Databases] = "PostgreSql",
                },
                new TestAdditionalText("schema/app.goql", schema)
            )
            .RunGenerators(CSharpCompilation.Create("AcrossTenants"))
            .GetRunResult();

    private static string Noted(string ofTheScalar, string rules) =>
        Shop($"{Policy}{rules}")
            .Replace("note: String?", "note: Note?", System.StringComparison.Ordinal)
            .Replace(
                Session,
                $"{Session}scalar Note extending String {ofTheScalar};\n",
                System.StringComparison.Ordinal
            );

    private static string Shop(string rules) =>
        Session
        + "postgres::extension btree_gist\nfunction fold(value: String): String = \"lower\"\n"
        + "extension Shop { short { this.code + this.slug } }\n"
        + "entity Shop { id: Int @primary; tenant_id: Uuid; code: String; note: String?; slug: String; room: Int; "
        + "starts: DateTime; ends: DateTime?; "
        + $"rules {{ {rules}{(rules.Contains("no_overlap") ? "; check(starts < ends)" : "")} }} }}";
}
