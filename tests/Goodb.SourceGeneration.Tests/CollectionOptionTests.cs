using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What stands in parentheses after the type of a collection (034).</summary>
public sealed class CollectionOptionTests
{
    private const string Line = """
        entity Line {
          id: Long @primary;
          order: Order;
          group: Int;
          position: Int;
          code: String;
          key: Int;
          owner: Int;
        }
        """;

    [Test]
    [Arguments("items: List<Line>(order: position);")]
    [Arguments("items: List<Line>(order: position desc);")]
    [Arguments("items: List<Line>(order: [group desc, position]);")]
    [Arguments("items: List<Line>(order: [key, owner desc]);")]
    [Arguments("items: Map<Long, Line>(key: id);")]
    public async Task An_option_of_the_collection_is_taken(string member)
    {
        await Assert.That(Of(member)).IsEmpty();
    }

    [Test]
    public async Task An_order_in_parentheses_orders_the_statement()
    {
        var generated = Filled.Generated(
            Schema("items: List<Line>(order: [group desc, position]);"),
            "query read() { from o in Order select o { items: { code } } }"
        );

        await Assert
            .That(generated)
            .Contains(
                """array_agg("items"."code" ORDER BY "items"."group" DESC, "items"."position" ASC, "items"."id" ASC)"""
            );
    }

    [Test]
    [Arguments("items: Set<Line>(order: position);", "'order'", "a Set takes")]
    [Arguments("items: Bag<Line>(key: code);", "'key'", "a Bag takes")]
    [Arguments("items: List<Line>(order: id, key: code);", "'key'", "a List takes 'order'")]
    [Arguments("items: Map<Long, Line>(key: id, order: id);", "'order'", "a Map takes 'key'")]
    [Arguments("items: List<Line>(sort: id);", "'sort'", "a List takes 'order'")]
    [Arguments("items: List<Line>(order: id, table: \"x\");", "'table'", "a List takes 'order'")]
    [Arguments("items: List<Line>(order: id, order: position);", "twice", "a List takes 'order'")]
    [Arguments("items: List<Line>(order: \"position\");", "without quotes", "a List takes 'order'")]
    [Arguments("items: List<Line>(order: []);", "'order' takes", "a List takes 'order'")]
    [Arguments("items: List<Line>(order: 1);", "'order' takes", "a List takes 'order'")]
    [Arguments("items: Map<Long, Line>(key: [id]);", "'key' takes", "a Map takes 'key'")]
    [Arguments("items: Map<Long, Line>(key: id desc);", "'key' takes", "a Map takes 'key'")]
    [Arguments("items: List<Line>();", "no option", "a List takes 'order'")]
    public async Task A_refused_option_is_said_once_with_those_of_the_kind(
        string member,
        string says,
        string takes
    )
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM300 ");
        await Assert.That(diagnostics[0]).Contains(says);
        await Assert.That(diagnostics[0]).Contains(takes);
    }

    [Test]
    [Arguments("items: List<Line>(from: id);", "'from'")]
    [Arguments("items: List<Line>(order: id, value: 1);", "'value'")]
    public async Task What_says_values_read_from_an_entity_is_not_of_entities(
        string member,
        string says
    )
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM406 ");
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    [Arguments("name: String(order: id);")]
    [Arguments("name: String?(key: id);")]
    [Arguments("name: Order(owner: id);")]
    public async Task What_is_no_collection_takes_no_options(string member)
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM300 ");
        await Assert.That(diagnostics[0]).Contains("'name' is no collection");
        await Assert.That(diagnostics[0]).Contains("'order'");
    }

    [Test]
    [Arguments("items: List<Line>(order id);")]
    [Arguments("items: List<Line>(order: id;")]
    [Arguments("items: List<Line>(order: [id, position);")]
    [Arguments("items: List<Line>(order: id,);")]
    [Arguments("items: List<Line>(order: [id,]);")]
    public async Task Options_that_cannot_be_read_are_a_syntax_error(string member)
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM001 ");
    }

    [Test]
    public async Task The_words_of_the_options_remain_names()
    {
        const string Units = """
            query read(key: Int, order: Int) {
              from owner in Line where owner.key == key && owner.owner == order select owner
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema(string.Empty), Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema(string.Empty), Units)).IsEmpty();
    }

    private static string Schema(string member) =>
        $"module app;\nentity Order {{ id: Long @primary; {member} }}\n{Line}";

    private static string[] Of(string member) => Filled.Diagnostics(Schema(member));
}
