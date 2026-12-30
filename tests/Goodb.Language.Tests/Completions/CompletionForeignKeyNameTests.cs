using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Completion of <c>@foreign_key(name: "…")</c>.</summary>
public sealed class CompletionForeignKeyNameTests
{
    [Test]
    [Arguments("room: Room @|", true)]
    [Arguments("room: Room? @when_deleted(null) @|", true)]
    [Arguments("room: Room by (tenant_id shared, code) @|", true)]
    [Arguments("room: Room @foreign_key(name: \"fk\") @|", false)]
    [Arguments("title: String @|", false)]
    [Arguments("rooms: Set<Room> @|", false)]
    [Arguments("tags: Set<String> @|", false)]
    public async Task It_is_offered_on_a_reference_alone(string member, bool isOffered)
    {
        var item = Asked.At(In(member)).Items.FirstOrDefault(x => x.Label == "foreign_key");

        await Assert.That(item is not null).IsEqualTo(isOffered);

        if (item is not null)
        {
            await Assert.That(item.Snippet).IsEqualTo("foreign_key($0)");
        }
    }

    [Test]
    public async Task Its_parentheses_take_the_name_and_nothing_after_it()
    {
        var inside = Asked.At(In("room: Room @foreign_key(|)"));
        var after = Asked.At(In("room: Room @foreign_key(name: \"fk\", |)"));

        await Assert.That(inside.Items.Select(x => x.Label)).IsEquivalentTo(["name"]);
        await Assert.That(after.Items).IsEmpty();
    }

    [Test]
    public async Task It_is_not_offered_in_front_of_an_entity()
    {
        var labels = Asked
            .At("module app\n@|\nentity A { id: Int @primary }")
            .Items.Select(x => x.Label);

        await Assert.That(labels).DoesNotContain("foreign_key");
    }

    private static string In(string member) =>
        $$"""
            module app
            entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }
            entity Booking { id: Int @primary; tenant_id: Int; {{member}} }
            """;
}
