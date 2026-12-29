using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of the indexes of a schema (063), beside what else changes with them.</summary>
public class CreateIndexTests
{
    private const string Members = "entity Item { id: Int @primary; v: Int; w: Int; }";

    // The table takes its new name before anything else of the block, and a derived name follows it.
    [Test]
    [Arguments("entity Item { id: Int @primary; v: Int @index; w: Int; }", "thing_v_idx")]
    [Arguments(
        "entity Item { id: Int @primary; v: Int; w: Int; rules { unique(v, where: w > 0); } }",
        "thing_v_key"
    )]
    [Arguments("entity Item { id: Int @primary; v: Int @index(name: \"ix\"); w: Int; }", "ix")]
    public async Task An_index_is_removed_by_the_name_that_the_renamed_table_gives_it(
        string entity,
        string name
    )
    {
        var text = Created(
            [$"create module m; create {entity}"],
            $"module m; @table(\"thing\") {Members}"
        );

        await Assert.That(text).Contains($"remove index(name: \"{name}\");");
    }

    // One value would be in two rows of the index.
    [Test]
    public async Task A_required_member_of_a_partial_unique_index_is_filled_with_a_value_for_each_row()
    {
        var text = Created(
            [$"create module m; create {Members}"],
            "module m; "
                + "entity Item { id: Int @primary; v: Int; w: Int; c: String; rules { unique(c, where: w > 0); } }"
        );

        await Assert
            .That(text)
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  add c: String?;
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add unique(c, where: w > 0);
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
            "module m; "
                + "entity Item { id: Int @primary; v: Int; w: Int; c: Int; rules { unique(v, where: c > 0); } }"
        );

        await Assert.That(text).Contains("add c: Int = todo;");
    }

    [Test]
    [Arguments("@index(name: \"held\")", "@index(name: \"held\")")]
    [Arguments("@index(name: \"held\")", "@unique(name: \"held\")")]
    [Arguments("@unique(name: \"held\")", "@index(name: \"held\")")]
    public async Task The_name_of_an_index_that_a_kept_table_has_is_told_of(
        string kept,
        string wanted
    )
    {
        var text = Created(
            [$"create module m; create entity Item {{ id: Int @primary; v: Int {kept}; w: Int; }}"],
            $"module m; entity Other {{ id: Int @primary; v: Int {wanted}; }}"
        );

        await Assert.That(text).Contains("\"held\" is the name");
        await Assert.That(text).Contains("`m.Item` keeps");
        await Assert.That(text).Contains("todo;");
    }

    // What the rename takes with it would be there twice under one name. 'M' is the member, before and after.
    [Test]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @index(name: \"ix\"); }",
        "entity Item { id: Int @primary; M: Int @index(name: \"ix\"); }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int; rules { index(id, where: M > 0, name: \"ix\"); } }",
        "entity Item { id: Int @primary; M: Int; rules { index(id, where: M > 0, name: \"ix\"); } }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }",
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @index(name: \"ix\"); }",
        "entity Item { id: Int @primary; M: Int; rules { index(M desc, name: \"ix\"); } }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int; rules { index(id, where: M > 0, name: \"ix\"); } }",
        "entity Item { id: Int @primary; M: Int; rules { index(id, where: M > 1, name: \"ix\"); } }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }",
        "entity Item { id: Int @primary; M: Int @check(M > 1, name: \"ix\"); }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }",
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }",
        "entity Item { id: Int @primary; M: Int @check(M > 0, name: \"ix\"); }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; k: Int; M: Int @check(M > 0, name: \"ix\"); }",
        "entity Item { id: Int @primary; k: Int @check(k > M, name: \"ix\"); M: Int; }"
    )]
    public async Task A_suggested_rename_works_as_it_is_written(string before, string after)
    {
        var created = $"create module m; create {before.Replace("M", "old")}";
        var schema = $"module m; {after.Replace("M", "fresh")}";
        var text = Created([created], schema);

        await Assert.That(text).Contains("// rename old to fresh;");

        await Assert
            .That(text)
            .Contains(
                "// Leave out each other line that says \"ix\" too: the rename takes it along,"
            );

        // The rename alone, and what the next 'create' writes after it, if it has anything to write.
        const string Renamed = "module m; alter entity Item { rename old to fresh; }";
        var next = Created([created, Renamed], schema);
        var all = next.Length == 0 ? new[] { created, Renamed } : [created, Renamed, next];

        await Assert.That(Created(all, schema)).IsEmpty();
    }

    // An unnamed index that changes together with a rename keeps its derived name after the rename, so leaving the
    // generated `add index(...)` in the same block gives ORM032.
    [Test]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @index; }",
        "entity Item { id: Int @primary; M: Int; rules { index(M desc); } }",
        "index(fresh desc)"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int; rules { index(id, where: M > 0); } }",
        "entity Item { id: Int @primary; M: Int; rules { index(id, where: M > 1); } }",
        "index(id, where: fresh > 1)"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int; rules { unique(M, where: M > 0); } }",
        "entity Item { id: Int @primary; M: Int; rules { unique(M, where: M > 1); } }",
        "unique(fresh, where: fresh > 1)"
    )]
    [Arguments(
        "entity Item { id: Int @primary; k: Int; M: Int; rules { postgres::index(M, include: (k)); } }",
        "entity Item { id: Int @primary; k: Int; M: Int; rules { postgres::index(M, include: (id)); } }",
        "postgres::index(fresh, include: (id))"
    )]
    [Arguments(
        "entity Item { id: Int @primary; M: Int @index; }",
        "entity Item { id: Int @primary; M: Int @index; }",
        "index(fresh)"
    )]
    public async Task A_suggested_rename_tells_to_leave_out_an_unnamed_index_it_takes_along(
        string before,
        string after,
        string addedIndex
    )
    {
        var created = $"create module m; create {before.Replace("M", "old")}";
        var schema = $"module m; {after.Replace("M", "fresh")}";
        var text = Created([created], schema);

        await Assert.That(text).Contains("// rename old to fresh;");

        await Assert
            .That(text)
            .Contains(
                $"// Leave out each other line that says `{addedIndex}` too: the rename takes it along,"
            );

        // Following the suggestion (rename alone) replays without ORM032, and the next create finishes the change.
        const string Renamed = "module m; alter entity Item { rename old to fresh; }";
        var next = Created([created, Renamed], schema);
        var all = next.Length == 0 ? new[] { created, Renamed } : [created, Renamed, next];

        await Assert.That(Created(all, schema)).IsEmpty();
    }

    // A collection of values is one column (037), and its annotations are read apart from those of other members.
    [Test]
    public async Task An_index_after_a_collection_of_values_is_added_and_replayed()
    {
        const string Without = "entity Item { id: Int @primary; tags: Set<String>; }";

        const string With =
            "entity Item { id: Int @primary; tags: Set<String> @postgres::index(using: \"gin\"); }";

        var added = Created([$"create module m; create {Without}"], $"module m; {With}");
        await Assert.That(added).Contains("add postgres::index(tags, using: \"gin\");");

        await Assert
            .That(Created([$"create module m; create {With}"], $"module m; {With}"))
            .IsEmpty();
    }

    [Test]
    public async Task An_adopted_entity_adds_the_second_of_two_indexes_that_say_the_same()
    {
        const string First = "unique(v, where: w > 0, name: \"k1\");";

        var text = Created(
            [
                $"create module m; external entity Item {{ id: Int @primary; v: Int; w: Int; rules {{ {First} }} }}",
            ],
            $"module m; entity Item {{ id: Int @primary; v: Int; w: Int; rules {{ {First} unique(v, where: w > 0, name: \"k2\"); }} }}"
        );

        var adopted = text[..text.IndexOf("alter entity", System.StringComparison.Ordinal)];

        await Assert.That(adopted).Contains("k1");
        await Assert.That(adopted).DoesNotContain("k2");
        await Assert.That(text).Contains("add unique(v, where: w > 0, name: \"k2\");");
    }

    // For the replay an adopted index is one that was added: nothing is left to write.
    [Test]
    public async Task An_adopted_index_is_one_that_the_migrations_have()
    {
        var text = Created(
            [
                $"create module m; create {Members}",
                "module m; alter entity Item { adopt index(v); adopt unique(w, where: v > 0); }",
            ],
            "module m; entity Item { id: Int @primary; v: Int @index; w: Int; rules { unique(w, where: v > 0); } }"
        );

        await Assert.That(text).IsEmpty();
    }
}
