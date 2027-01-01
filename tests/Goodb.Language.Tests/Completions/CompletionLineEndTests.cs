using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 090: completion after a complete line without a semicolon.</summary>
public sealed class CompletionLineEndTests
{
    private const string Store = """
        module shop

        entity Customer {
          id: Uuid @primary
          name: String
        }

        entity Order {
          id: Int @primary @generated
          buyer: Customer
          note: String?
          total: Int
        }
        """;

    [Test]
    [Arguments("module shop\n|")]
    [Arguments("module shop\nscalar Code extending String @max_length(3)\n|")]
    [Arguments("module shop\nalias Label = String\n|")]
    [Arguments("module shop\nsession tenant_id: Uuid\n|")]
    [Arguments("module shop\nfunction folded(value: String): String = \"lower\"\n|")]
    public async Task Top_level_starters_are_offered_on_a_new_line_after_a_complete_declaration(
        string text
    )
    {
        var labels = Asked.Labels(text);

        await Assert.That(labels).Contains("entity");
        await Assert.That(labels).Contains("scalar");
        await Assert.That(labels).Contains("query");
        await Assert.That(labels).Contains("mutation");
    }

    [Test]
    [Arguments("let t = o.total |")]
    [Arguments("let t = o.total |select o")]
    [Arguments("let t = o.total wh|")]
    [Arguments("let t = o.total; |")]
    public async Task Clauses_are_offered_on_the_line_of_a_let(string clause)
    {
        var labels = Asked.Labels($"module shop\nquery q() {{ from o in Order {clause} }}", Store);

        await Assert.That(labels).Contains("where");
    }

    [Test]
    public async Task Entity_body_offers_rules_and_multiline_member_annotations_without_semicolons()
    {
        var afterMember = Asked.Labels(
            "module shop\nentity Product {\n  id: Int @primary\n  name: String\n  |\n}"
        );

        var halfTypedRules = Asked.Labels(
            "module shop\nentity Product {\n  id: Int @primary\n  ru|\n}"
        );

        var nextLineAnnotation = Asked.Labels(
            "module shop\nentity Product {\n  id: Int @primary\n  code: String\n  @|\n}"
        );

        var afterRule = Asked.Labels(
            "module shop\nentity Product {\n  id: Int @primary\n  a: Int\n  b: Int\n  rules {\n    unique(a, b)\n    |\n  }\n}"
        );

        await Assert.That(afterMember).Contains("rules");
        await Assert.That(halfTypedRules).Contains("rules");
        await Assert.That(nextLineAnnotation).Contains("unique");
        await Assert.That(nextLineAnnotation).Contains("max_length");
        await Assert.That(afterRule).Contains("check");
        await Assert.That(afterRule).Contains("index");
    }

    [Test]
    public async Task Query_and_mutation_blocks_offer_next_item_on_a_new_line_without_comma_or_semicolon()
    {
        var inShape = Asked.Labels(
            "module shop\nquery q() {\n  from o in Order\n  select o {\n    total\n    |\n  }\n}",
            Store
        );

        var inProjection = Asked.Labels(
            "module shop\nquery q() {\n  from o in Order\n  select {\n    o.total\n    o.|\n  }\n}",
            Store
        );

        var inInsert = Asked.Labels(
            "module shop\nmutation m() {\n  insert Order o {\n    o.total = 1\n    |\n  }\n}",
            Store
        );

        var inUpdate = Asked.Labels(
            "module shop\nmutation m() {\n  update Order o where o.id == 1 set {\n    o.total = 1\n    |\n  }\n}",
            Store
        );

        var inReturning = Asked.Labels(
            "module shop\nmutation m() {\n  update Order o where o.id == 1 set { o.total = 1 } returning one {\n    o.id\n    |\n  }\n}",
            Store
        );

        var afterLet = Asked.Labels(
            "module shop\nquery q() {\n  from o in Order\n  let t = o.total\n  |\n  select o\n}",
            Store
        );

        var afterCommand = Asked.Labels(
            "module shop\nmutation m() {\n  insert Order o { o.total = 1 }\n  |\n}",
            Store
        );

        await Assert.That(inShape).Contains("note").And.Contains("buyer");
        await Assert.That(inProjection).Contains("id").And.Contains("note");
        await Assert.That(inInsert).Contains("o.note").And.Contains("o.buyer");
        await Assert.That(inUpdate).Contains("o.note").And.Contains("o.buyer");
        await Assert.That(inReturning).Contains("o.note").And.Contains("o.total");
        await Assert.That(afterLet).Contains("where").And.Contains("select");
        await Assert.That(afterCommand).Contains("insert").And.Contains("atomic");
    }

    // ORM655 refuses a second item there, and nothing goes on with these.
    [Test]
    [Arguments("query q() { from o in Order select o { total | } }")]
    [Arguments("query q() { from o in Order select o { total no| } }")]
    [Arguments("query q() { from o in Order select o { t = o.total | } }")]
    [Arguments("query q() { from o in Order select o { buyer: name | } }")]
    [Arguments("query q() { from o in Order select { o.total | } }")]
    [Arguments("query q() { from o in Order select { t = o.total | } }")]
    [Arguments("query q() { from o in Order group o by { t = o.total | } into g select { g.t } }")]
    [Arguments("mutation m() { insert Order o { o.total = 1 | } }")]
    [Arguments("mutation m() { update Order o where o.id == 1 set { o.total = 1 | } }")]
    [Arguments(
        "mutation m() { update Order o where o.id == 1 set { o.total = 1 } returning one { o.id | } }"
    )]
    public async Task No_item_is_offered_on_the_line_of_another_without_a_semicolon(string unit)
    {
        var labels = Asked.Labels("module shop\n" + unit, Store);

        await Assert.That(labels).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from o in Order select o { total; | } }", "note")]
    [Arguments("query q() { from o in Order select o { t = o.total; | } }", "note")]
    [Arguments("mutation m() { insert Order o { o.total = 1; | } }", "o.note")]
    [Arguments(
        "mutation m() { update Order o where o.id == 1 set { o.total = 1 } returning one { o.id; | } }",
        "o.note"
    )]
    public async Task An_item_is_offered_on_the_line_of_another_after_a_semicolon(
        string unit,
        string item
    )
    {
        var labels = Asked.Labels("module shop\n" + unit, Store);

        await Assert.That(labels).Contains(item);
    }

    [Test]
    [Arguments("o.total = p in [1\n    o.note = |")]
    [Arguments("o.total = p in [1,\n    o.note = |")]
    [Arguments("o.total = p in [\n    o.note = |")]
    [Arguments("o.total = p in [p\n    o.note = |")]
    [Arguments("o.total = p in [(1)\n    o.note = |")]
    [Arguments("o.total = p in [(1,\n    o.note = |")]
    public async Task An_unclosed_list_does_not_reach_into_the_next_assignment(string assignments)
    {
        var open = Asked.Labels(Updating(assignments), Store);

        var closed = Asked.Labels(Updating("o.total = p in [1]\n    o.note = |"), Store);

        await Assert.That(closed).Contains("o").And.Contains("p").And.Contains("now");
        await Assert.That(open).IsEquivalentTo(closed);
    }

    [Test]
    [Arguments("o.total = p in [\n    |\n  ]")]
    [Arguments("o.total = p in [1,\n    |\n  ]")]
    [Arguments("o.total = p in [1,\n    2\n    , |]")]
    [Arguments("o.total = p in [true,\n    false,\n    |]")]
    [Arguments("o.total = p in [\n    p,\n    |]")]
    [Arguments("o.total = p in [1,\n    now(),\n    |]")]
    [Arguments("o.total = p in [\n    now() |]")]
    [Arguments("o.total = p in [\n    (\n    o.total + |)\n  ]")]
    public async Task A_list_over_several_lines_offers_no_names(string assignments)
    {
        var labels = Asked.Labels(Updating(assignments), Store);

        await Assert.That(labels).IsEmpty();
    }

    [Test]
    [Arguments("+=", "[1,")]
    [Arguments("-=", "[")]
    [Arguments("??=", "[1,")]
    public async Task An_unclosed_list_stops_at_a_compound_assignment(string assigns, string list)
    {
        var open = Asked.Labels(Updating($"o.total = p in {list}\n    o.total {assigns} |"), Store);

        var closed = Asked.Labels(Updating($"o.total = p in [1]\n    o.total {assigns} |"), Store);

        await Assert.That(closed).Contains("p");
        await Assert.That(open).IsEquivalentTo(closed);
    }

    private static string Updating(string assignments) =>
        $"module shop\nmutation m(p: Int) {{\n  update Order o where o.id == p set {{\n    {assignments}\n  }}\n}}";

    // Feature 113: a 'null' branch ends at its line, and what is asked about is of the next one.
    [Test]
    [Arguments("")]
    [Arguments("ke")]
    public async Task A_name_is_offered_on_the_line_after_a_null_branch(string written)
    {
        var text = $$"""
            module shop
            function f(first: Bool, value: Int) {
              let kept = first ? value : null
              {{written}}|
            }
            """;

        await Assert.That(Asked.Labels(text)).Contains("kept").And.Contains("value");
    }
}
