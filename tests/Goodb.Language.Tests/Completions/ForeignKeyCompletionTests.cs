namespace Goodb.SourceGeneration.Completions;

/// <summary>Completion inside <c>@foreign_key(…) -> Entity(…)</c> (076).</summary>
public sealed class ForeignKeyCompletionTests
{
    private const string School = """
        module school;

        entity Room {
            id: Uuid @primary;
            code: String @unique;
            tags: Set<String>;
            bookings: Set<Booking>;
        }

        trait Named { title: String; }

        """;

    private const string Booking = """

        entity Booking {
            id: Uuid @primary;
            room_code: String?;
            tags: Set<String>;
        }
        """;

    [Test]
    public async Task The_target_is_an_entity_with_a_table()
    {
        var labels = Asked.Labels(School + "@foreign_key(room_code) -> |" + Booking, Asked.Shop);

        await Assert.That(labels).Contains("Room");
        await Assert.That(labels).Contains("Booking");
        await Assert.That(labels).Contains("Customer");
        await Assert.That(labels).DoesNotContain("Named");
    }

    [Test]
    public async Task After_a_module_the_target_is_one_of_its_entities()
    {
        var labels = Asked.Labels(
            School + "@foreign_key(room_code) -> shop.|" + Booking,
            Asked.Shop
        );

        await Assert.That(labels).IsEquivalentTo(["Customer"]);
    }

    [Test]
    public async Task The_columns_of_the_target_are_its_key_members_without_collections()
    {
        var labels = Asked.Labels(School + "@foreign_key(room_code) -> Room(|)" + Booking);

        await Assert.That(labels).IsEquivalentTo(["code", "id"]);
    }

    [Test]
    public async Task A_column_that_is_named_is_not_offered_again()
    {
        var labels = Asked.Labels(School + "@foreign_key(id, room_code) -> Room(id, |)" + Booking);

        await Assert.That(labels).IsEquivalentTo(["code"]);
    }

    [Test]
    public async Task On_delete_takes_its_three_actions()
    {
        var list = Asked.At(
            School + "@foreign_key(room_code, on_delete: |) -> Room(code)" + Booking
        );

        await Assert
            .That(list.Items.Select(x => x.Text))
            .IsEquivalentTo(["\"cascade\"", "\"restrict\"", "\"set_null\""]);
    }

    [Test]
    public async Task The_left_side_offers_key_members_first_and_named_arguments_after()
    {
        var first = Asked.Labels(School + "@foreign_key(|) -> Room(code)" + Booking);
        var after = Asked.Labels(School + "@foreign_key(room_code, |) -> Room(code)" + Booking);

        await Assert.That(first).Contains("room_code");
        await Assert.That(first).DoesNotContain("tags");
        await Assert.That(first).DoesNotContain("on_delete");
        await Assert.That(first).DoesNotContain("name");

        await Assert.That(after).Contains("id");
        await Assert.That(after).Contains("on_delete");
        await Assert.That(after).Contains("name");
    }

    [Test]
    public async Task The_annotation_writes_the_arrow()
    {
        var list = Asked.At(School + "@foreign|" + Booking);

        var item = list.Items.Single(x => x.Label == "foreign_key");

        await Assert.That(item.Snippet).IsEqualTo("foreign_key($1) -> $0");
    }
}
