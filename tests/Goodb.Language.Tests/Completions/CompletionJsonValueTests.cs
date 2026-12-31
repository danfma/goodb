using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 089: completion for reading values inside a <c>Json</c>.</summary>
public sealed class CompletionJsonValueTests
{
    private const string Header = """
        module app

        entity Event {
          id: Int @primary
          payload: Json
          labels: Map<String, String>
        }

        entity Note {
          id: Int @primary
          event: Event
        }

        """;

    [Test]
    [Arguments("query q() { from e in Event where e.payload[\"city\"] | }")]
    [Arguments("query q() { from e in Event where e.payload[\"customer\"][\"city\"] | }")]
    [Arguments("query q() { from n in Note where n.event.payload[\"city\"] | }")]
    [Arguments("query q() { from e in Event let p = e.payload; where p[\"city\"] | }")]
    [Arguments("query q() { from e in Event select e { id; city = e.payload[\"city\"] | } }")]
    public async Task Offers_as_after_keyed_json(string unit)
    {
        var list = Asked.At(Header + unit);

        await Assert.That(list.Items.Select(x => x.Label)).Contains("as");
    }

    // 'as' replaces the word that stands there, and a member would be a second item on the line (ORM655).
    [Test]
    [Arguments("e.payload[\"city\"] |")]
    [Arguments("e.payload[\"city\"] |as Long")]
    public async Task Offers_only_as_after_keyed_json_in_a_shape(string value)
    {
        var labels = Asked.Labels(
            Header
                + $"query q() {{\n  from e in Event\n  select e {{\n    id\n    city = {value}\n  }}\n}}"
        );

        await Assert.That(labels).IsEquivalentTo(["as"]);
    }

    [Test]
    public async Task Does_not_offer_as_after_a_map_item()
    {
        var list = Asked.At(Header + "query q() { from e in Event where e.labels[\"k\"] | }");

        await Assert.That(list.Items.Select(x => x.Label)).DoesNotContain("as");
    }

    [Test]
    [Arguments("query q() { from e in Event where e.payload[\"city\"] as | }")]
    [Arguments("query q() { from e in Event where e.payload[\"customer\"][\"city\"] as | }")]
    [Arguments("query q() { from e in Event select e { id; total = e.payload[\"total\"] as | } }")]
    [Arguments(
        "mutation m() { update Event e where e.payload[\"city\"] as | set { e.payload = \"{}\" } }"
    )]
    public async Task Offers_the_nine_supported_types_after_as(string unit)
    {
        var list = Asked.At(Header + unit);

        await Assert
            .That(list.Items.Select(x => x.Label))
            .IsEquivalentTo([
                "Bool",
                "Byte",
                "Decimal",
                "Double",
                "Float",
                "Int",
                "Long",
                "Short",
                "String",
            ]);
    }

    [Test]
    public async Task Offers_string_members_on_let_bound_to_json_string()
    {
        var list = Asked.At(
            Header
                + "query q() { from e in Event let city = e.payload[\"city\"] as String; where city.| select e }"
        );

        await Assert.That(list.Items.Select(x => x.Label)).Contains("ToLower");
    }
}
