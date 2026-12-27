using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of the indexes of a schema (063), beside what else changes with them.</summary>
public class CreateIndexTests
{
    private const string Members = "entity Item { id: Int @primary; v: Int; w: Int; }";

    // The table takes its new name before anything else of the block, and a derived name follows it.
    [Test]
    [Arguments("@index(v)", "thing_v_idx")]
    [Arguments("@unique(v, where: w > 0)", "thing_v_key")]
    [Arguments("@index(v, name: \"ix\")", "ix")]
    public async Task An_index_is_removed_by_the_name_that_the_renamed_table_gives_it(
        string index,
        string name
    )
    {
        var text = Created(
            [$"create module m; create {index} {Members}"],
            $"module m; @table(\"thing\") {Members}"
        );

        await Assert.That(text).Contains($"remove @index(name: \"{name}\");");
    }

    // One value would be in two rows of the index.
    [Test]
    public async Task A_required_member_of_a_partial_unique_index_is_filled_with_a_value_for_each_row()
    {
        var text = Created(
            [$"create module m; create {Members}"],
            "module m; @unique(c, where: w > 0) "
                + "entity Item { id: Int @primary; v: Int; w: Int; c: String; }"
        );

        await Assert
            .That(text)
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  add c: String?;
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add @unique(c, where: w > 0);
                }

                // Give each row that exists its own value before the members below are required.
                todo;

                alter entity Item {
                  alter c: String;
                }

                """
            );
    }

    // What only the condition reads may be one value in every row.
    [Test]
    public async Task A_required_member_of_the_condition_alone_is_filled_by_one_value()
    {
        var text = Created(
            [$"create module m; create {Members}"],
            "module m; @unique(v, where: c > 0) "
                + "entity Item { id: Int @primary; v: Int; w: Int; c: Int; }"
        );

        await Assert.That(text).Contains("add c: Int = todo;");
    }

    [Test]
    [Arguments("@index(v, name: \"held\")", "@index(v, name: \"held\")")]
    [Arguments("@index(v, name: \"held\")", "@unique(v, name: \"held\")")]
    [Arguments("@unique(v, name: \"held\")", "@index(v, name: \"held\")")]
    public async Task The_name_of_an_index_that_a_kept_table_has_is_told_of(
        string kept,
        string wanted
    )
    {
        var text = Created(
            [$"create module m; create {kept} {Members}"],
            $"module m; {wanted} entity Other {{ id: Int @primary; v: Int; }}"
        );

        await Assert.That(text).Contains("\"held\" is the name");
        await Assert.That(text).Contains("`m.Item` keeps");
        await Assert.That(text).Contains("todo;");
    }

    // What the rename takes with it would be added twice under one name.
    [Test]
    [Arguments("@index({0}, name: \"ix\")")]
    [Arguments("@index(id, where: {0} > 0, name: \"ix\")")]
    [Arguments("@check({0} > 0, name: \"ix\")")]
    public async Task A_suggested_rename_says_what_follows_it(string over)
    {
        var entity = " entity Item { id: Int @primary; {0}: Int; }";
        string Of(string member) => (over + entity).Replace("{0}", member);

        var text = Created([$"create module m; create {Of("old")}"], $"module m; {Of("fresh")}");

        await Assert.That(text).Contains("// rename old to fresh;");
        await Assert
            .That(text)
            .Contains("// Leave out the `add` of \"ix\" too, which the rename takes along.");
    }

    // The rename takes the old definition, and the new one would be asked for only by the next 'create'.
    [Test]
    [Arguments(
        "@index(old, name: \"ix\")",
        "@index(fresh desc, name: \"ix\")",
        "remove @index(name: \"ix\");"
    )]
    [Arguments(
        "@index(id, where: old > 0, name: \"ix\")",
        "@index(id, where: fresh > 1, name: \"ix\")",
        "remove @index(name: \"ix\");"
    )]
    [Arguments(
        "@check(old > 0, name: \"ix\")",
        "@check(fresh > 1, name: \"ix\")",
        "remove constraint \"ix\";"
    )]
    public async Task A_suggested_rename_removes_what_says_something_else(
        string before,
        string after,
        string removal
    )
    {
        var created =
            $"create module m; create {before} entity Item {{ id: Int @primary; old: Int; }}";
        var schema = $"module m; {after} entity Item {{ id: Int @primary; fresh: Int; }}";

        var text = Created([created], schema);

        await Assert.That(text).Contains($"// {removal}");
        await Assert.That(text).DoesNotContain("which the rename takes along");

        // Written as it is suggested, it leaves nothing for the next one.
        var suggested =
            $"module m; alter entity Item {{ rename old to fresh; {removal} add {after}; }}";
        await Assert.That(Created([created, suggested], schema)).IsEmpty();
    }

    // A collection of values is one column (037), and its annotations are read apart from those of other members.
    [Test]
    public async Task An_index_after_a_collection_of_values_is_added_and_replayed()
    {
        const string Without = "entity Item { id: Int @primary; tags: Set<String>; }";

        const string With =
            "entity Item { id: Int @primary; tags: Set<String> @postgres::index(using: \"gin\"); }";

        var added = Created([$"create module m; create {Without}"], $"module m; {With}");
        await Assert.That(added).Contains("add @postgres::index(tags, using: \"gin\");");

        await Assert
            .That(Created([$"create module m; create {With}"], $"module m; {With}"))
            .IsEmpty();
    }

    [Test]
    public async Task An_adopted_entity_adds_the_second_of_two_indexes_that_say_the_same()
    {
        const string First = "@unique(v, where: w > 0, name: \"k1\")";

        var text = Created(
            [$"create module m; external {First} {Members}"],
            $"module m; {First} @unique(v, where: w > 0, name: \"k2\") {Members}"
        );

        var adopted = text[..text.IndexOf("alter entity", System.StringComparison.Ordinal)];

        await Assert.That(adopted).Contains("k1");
        await Assert.That(adopted).DoesNotContain("k2");
        await Assert.That(text).Contains("add @unique(v, where: w > 0, name: \"k2\");");
    }
}
