using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What `create` writes for a collection of values, which is a column (037). `Created` replays what it gives.
public class CreateValueCollectionTests
{
    private const string Head = "module m; entity Item { id: Int @primary; ";

    private const string Created1 = "create module m; create entity Item { id: Int @primary; ";

    private static string[] From(string members) => [Created1 + members + " }"];

    [Test]
    public async Task A_member_added_to_a_table_with_rows_asks_for_nothing()
    {
        await Assert
            .That(
                Created(
                    From(""),
                    Head
                        + "tags: Set<String>; images: List<String> @column(\"image_urls\"); marks: Bag<Long>; titles: Map<String, String>; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  add tags: Set<String>
                  add images: List<String> @column("image_urls")
                  add marks: Bag<Long>
                  add titles: Map<String, String>
                }

                """
            );
    }

    [Test]
    [Arguments("tags: String;", "tags: Set<String>;")]
    [Arguments("tags: Set<String>;", "tags: String;")]
    [Arguments("tags: Set<String>;", "tags: Set<Int>;")]
    [Arguments("tags: Set<Int>;", "tags: Set<Long>;")]
    [Arguments("tags: Set<String>;", "tags: List<String>;")]
    [Arguments("tags: List<String>;", "tags: Bag<String>;")]
    [Arguments("tags: Set<String>;", "tags: Map<String, String>;")]
    [Arguments("tags: Map<String, Int>;", "tags: Map<Int, Int>;")]
    public async Task A_member_that_becomes_or_changes_a_collection_needs_a_command(
        string before,
        string after
    )
    {
        var text = Created(From(before), Head + after + " }");

        await Assert.That(text).Contains("declare {");
        await Assert.That(text).Contains("alter " + after.TrimEnd(';'));
        await Assert.That(text).Contains("todo");
    }

    [Test]
    public async Task A_member_that_leaves_is_kept_and_one_that_comes_back_is_restored()
    {
        const string Kept = "module m; alter entity Item { keep tags }";

        await Assert.That(Created(From("tags: Set<String>;"), Head + "}")).Contains("keep tags");

        var back = Created([.. From("tags: Set<String>;"), Kept], Head + "tags: Set<String>; }");

        await Assert.That(back).Contains("restore tags: Set<String>");
        await Assert.That(back).DoesNotContain("todo");
    }

    [Test]
    public async Task A_member_that_does_not_change_writes_nothing()
    {
        const string Members = "tags: Set<String>; titles: Map<String, Decimal>;";

        await Assert.That(Created(From(Members), Head + Members + " }")).IsEqualTo("");
    }
}
