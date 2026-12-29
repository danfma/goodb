using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 052 where it meets session values and policies (041), column types (044), shared parts (040), and the items
/// and collections of 047.
/// </summary>
public sealed class MissingValueIntegrationTests
{
    private const string Schema = """
        module app;

        session member: Int;

        scalar Email extending String @postgres::column_type("public.citext");

        entity Student { id: Int @primary; tenant: Uuid; rules { unique(tenant, id); } }

        entity Owned { id: Int @primary; owner: Int? @default(session::member); rules { postgres::policy(owner == session::member); } }

        entity Strict { id: Int @primary; owner: Int @default(session::member); }

        entity Enrolment { id: Int @primary; tenant: Uuid; student: Student? by (tenant shared, id); }

        entity Account { id: Int @primary; email: Email?; tags: Set<String>; }

        entity Label { id: Int @primary; box: Box; locale: String; text: String; rules { unique(box, locale); } }

        entity Box {
          id: Int @primary;
          name: String;
          note: String?;
          words: Map<String, String>;
          titles: Map<String, Label>(key: locale);
          locales: Set<String>(from: Label, value: locale);
        }
        """;

    [Test]
    [Arguments("query q(p: Int?) { from o in Owned where o.owner == p select o }")]
    [Arguments("query q(p: Int?) { from o in Owned where session::member == p select o }")]
    [Arguments("query q(p: String?) { from a in Account where a.email == p select a }")]
    [Arguments("query q(p: String?) { from a in Account where a.email.Contains(p) select a }")]
    [Arguments("query q(p: String?) { from b in Box select b { w = b.words[p] } }")]
    [Arguments("query q(p: String?) { from b in Box select b { t = b.titles[p] { text } } }")]
    [Arguments("query q(p: String?) { from b in Box where b.titles[p]?.text == \"x\" select b }")]
    [Arguments("query q(p: String?) { from b in Box where b.words[p] is null select b }")]
    [Arguments("query q(p: String?) { from b in Box where b.locales.Contains(p) select b }")]
    public async Task A_missing_parameter_is_not_sought_through_what_others_added(string unit)
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert.That(diagnostics.Single()).Contains("'p' may be missing");
    }

    [Test]
    [Arguments(
        "query q(p: Int?) { from o in Owned where o.owner == (p ?? session::member) select o }"
    )]
    [Arguments(
        "query q(p: Int?) { from o in Owned where p is null || o.owner == session::member select o }"
    )]
    [Arguments("query q(p: String?) { from b in Box select b { w = b.words[p ?? \"en\"] } }")]
    [Arguments(
        "query q() { from b in Box where b.words[\"en\"] is null && b.titles[\"en\"] is null select b }"
    )]
    [Arguments("query q() { from b in Box where b.titles[\"en\"]?.text is not null select b }")]
    [Arguments("mutation m(id: Int) { update Owned o where o.id == id set { o.owner = null } }")]
    [Arguments("mutation m(id: Int, owner: Int?) { insert Owned o { o.id = id o.owner = owner } }")]
    [Arguments(
        "mutation m(id: Int) { update Enrolment e where e.id == id set { e.student = null } }"
    )]
    [Arguments(
        "mutation m(id: Int) { update Box b where b.id == id set { b.note = b.words[\"en\"] } }"
    )]
    [Arguments(
        "mutation m(id: Int, p: String?) { update Box b where b.id == id set { b.note = b.words[\"en\"] ?? p } }"
    )]
    public async Task A_missing_value_is_taken_beside_them(string unit)
    {
        await Assert.That(Filled.Diagnostics(Schema, unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, unit)).IsEmpty();
    }

    [Test]
    [Arguments(
        "mutation m(id: Int) { update Strict s where s.id == id set { s.owner = null } }",
        "'owner' is required"
    )]
    [Arguments(
        "mutation m(id: Int) { update Enrolment e where e.id == id set { e.tenant = null } }",
        "'tenant' is required"
    )]
    [Arguments(
        "mutation m(id: Int, t: Uuid?) { update Enrolment e where e.id == id set { e.tenant = t } }",
        "'tenant' is required"
    )]
    [Arguments(
        "mutation m(id: Int) { update Account a where a.id == id set { a.tags = null } }",
        "'tags' is required"
    )]
    [Arguments(
        "mutation m(id: Int, p: String?) { update Box b where b.id == id set { b.name = b.words[\"en\"] ?? p } }",
        "'name' is required"
    )]
    [Arguments(
        "mutation m(id: Int, p: String?) { update Box b where b.id == id set { b.words[\"a\"] = p } }",
        "the String? parameter 'p'"
    )]
    [Arguments(
        "mutation m(id: Int, p: String?) { update Box b where b.id == id set { b.words[p] = \"x\" } }",
        "'p'"
    )]
    public async Task A_missing_value_is_refused_where_nothing_holds_it(string unit, string said)
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert.That(diagnostics.Single()).Contains(said);
    }

    // What a collection reads from the rows of an entity is not written, whatever is given to it.
    [Test]
    [Arguments("mutation m(id: Int) { update Box b where b.id == id set { b.locales = null } }")]
    [Arguments("query q() { from b in Box select b { w = b.words[null] } }")]
    [Arguments("query q() { from o in Owned where o.owner == null select o }")]
    public async Task A_null_where_no_value_is_assigned_is_refused(string unit)
    {
        await Assert.That(Filled.Diagnostics(Schema, unit)).IsNotEmpty();
    }

    [Test]
    public async Task A_policy_takes_no_null_in_its_condition()
    {
        var diagnostics = Filled.Diagnostics(
            "module app;\nsession member: Int;\n"
                + "entity Owned { id: Int @primary; owner: Int?; rules { postgres::policy(owner == null); } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task A_missing_value_is_written_to_a_column_of_another_type_as_it_is_read()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation give(id: Int, email: String?) { update Account a where a.id == id set { a.email = email } }\n"
                + "mutation take(id: Int) { update Account a where a.id == id set { a.email = null } }"
        );

        await Assert.That(generated).Contains("SET \"email\" = $1::public.citext WHERE");
        await Assert.That(generated).Contains("SET \"email\" = NULL WHERE");
    }
}
