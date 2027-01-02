using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What `create` writes for a collection with a table of its own (048). `Created` replays what it gives.
public class CreateCollectionTableTests
{
    private const string Head = "module m; entity Item { id: Int @primary; ";

    private const string Created1 = "create module m; create entity Item { id: Int @primary; ";

    private const string Titles = "titles: Map<String, String>(table: \"titles\"); ";

    private static string[] From(string members) => [Created1 + members + " }"];

    [Test]
    public async Task An_added_collection_is_added_to_the_entity()
    {
        await Assert
            .That(Created(From(""), Head + Titles + "}"))
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  add titles: Map<String, String>(table: "titles")
                }

                """
            );
    }

    [Test]
    public async Task A_collection_that_does_not_change_writes_nothing()
    {
        const string Members =
            Titles
            + "addresses: List<record { street: String @max_length(3); }>(table: \"addresses\"); ";

        var project =
            "module m; record Address { street: String @max_length(3) } entity Item { id: Int @primary; "
            + Titles
            + "addresses: List<Address>(table: \"addresses\"); }";

        await Assert.That(Created(From(Members), project)).IsEqualTo("");
    }

    [Test]
    [Arguments("titles: Map<String, String>(table: \"names\");")]
    [Arguments("titles: Map<String, String>(table: \"titles\", value: \"text\");")]
    public async Task A_changed_option_restates_the_collection(string after)
    {
        await Assert
            .That(Created(From(Titles), Head + after + " }"))
            .Contains("alter " + after.TrimEnd(';'));
    }

    [Test]
    public async Task A_collection_that_leaves_is_left_to_a_person()
    {
        var text = Created(From(Titles), Head + "}");

        await Assert.That(text).Contains("todo");
        await Assert.That(text).Contains("`alter entity Item { drop titles }`");
        await Assert
            .That(
                text.Split('\n')
                    .Where(x => !x.TrimStart().StartsWith("//", System.StringComparison.Ordinal))
            )
            .DoesNotContain("drop");
    }

    [Test]
    [Arguments("titles: Set<String>(table: \"titles\");", "is a Map")]
    [Arguments("titles: Map<String, Int>(table: \"titles\");", "does not widen")]
    public async Task A_change_that_moves_data_is_left_to_a_person(string after, string problem)
    {
        var text = Created(From(Titles), Head + after + " }");

        await Assert.That(text).Contains("todo");
        await Assert.That(text).Contains(problem);
    }

    [Test]
    public async Task A_required_member_of_a_record_is_left_to_a_person()
    {
        var text = Created(
            From("a: List<record { street: String; }>(table: \"a\"); "),
            "module m; record A { street: String; number: Int } entity Item { id: Int @primary; a: List<A>(table: \"a\") }"
        );

        await Assert.That(text).Contains("todo");
        await Assert.That(text).Contains("takes 'number'");
    }

    [Test]
    public async Task A_member_that_takes_the_table_of_another_is_left_as_a_rename()
    {
        var text = Created(From(Titles), Head + "names: Map<String, String>(table: \"titles\"); }");

        await Assert.That(text).Contains("todo");
        await Assert.That(text).Contains("`alter entity Item { rename titles to names }`");
        await Assert.That(text).DoesNotContain("add names");
    }

    [Test]
    public async Task An_owner_that_takes_the_collection_table_of_another_is_left_as_a_rename()
    {
        var project = "module m; entity Thing { id: Int @primary; " + Titles + "}";

        var text = Created(From(Titles), project);

        await Assert.That(text).Contains("// rename entity Item to Thing");
        await Assert.That(text).DoesNotContain("create entity Thing");
        await Assert.That(text).DoesNotContain("keep entity Item");
    }

    // #417: the way that keeps the rows, and nothing else, is what the 'todo' of the entity says.
    [Test]
    public async Task An_entity_over_the_table_of_a_collection_that_leaves_is_led_to_the_declare()
    {
        const string project =
            "module m; entity Item { id: Int @primary } @table(\"titles\") entity Title "
            + "{ item: Item @when_deleted(delete); key: String; value: String; rules { primary(item, key) } }";

        var text = Created(From(Titles), project);

        await Assert
            .That(text)
            .Contains(
                "`declare { alter entity Item { drop titles }; create @table(\"titles\") entity Title { … } } run {}`"
            )
            .And.Contains("'A Collection That Becomes An Entity'")
            .And.DoesNotContain("takes the name of the table")
            .And.DoesNotContain("lacks the foreign key");

        // What it says leaves nothing to write.
        string[] written =
        [
            .. From(Titles),
            "module m; declare { alter entity Item { drop titles }; create @table(\"titles\") entity Title "
                + "{ item: Item @when_deleted(delete); key: String; value: String; rules { primary(item, key) } } } run {}",
        ];

        await Assert.That(Created(written, project)).IsEqualTo("");
    }

    // #473: the table of a collection refers to its owner alone, so a tenant that is a reference needs a key of its own.
    [Test]
    public async Task The_foreign_keys_that_the_table_lacks_are_told_with_their_SQL()
    {
        const string shop = "entity Shop { id: Uuid @primary }";
        const string order = "entity Order { shop: Shop; id: Int; ";
        const string key = "rules { primary(shop, id) } }";

        var before =
            $"create module m; create {shop}; create {order} lines: List<String>(table: \"order_line\"); {key}";

        var text = Created(
            [before],
            $"module m; {shop} {order} {key} @table(\"order_line\") entity Line {{ shop: Shop @column(\"order_shop_id\"); "
                + "order: Order by (shop shared, id) @when_deleted(delete); position: Int; value: String; "
                + "rules { primary(shop, order, position) } }"
        );

        await Assert
            .That(text)
            .Contains("lacks the foreign key \"order_line_order_shop_id_fkey\"")
            .And.Contains(
                "`run { postgres::sql { ALTER TABLE \"m\".\"order_line\" ADD CONSTRAINT \"order_line_order_shop_id_fkey\" "
                    + "FOREIGN KEY (\"order_shop_id\") REFERENCES \"m\".\"shop\" (\"id\"); } }`"
            )
            .And.DoesNotContain("order_line_order_shop_id_order_id_fkey");
    }

    // #417: a collection that only changes its table did not leave, so to drop it is no advice, and it has no 'todo'.
    [Test]
    public async Task An_entity_over_the_table_that_a_collection_lets_go_is_not_led_to_drop_it()
    {
        var text = Created(
            From(Titles),
            Head
                + "titles: Map<String, String>(table: \"names\") } @table(\"titles\") entity Title { id: Int @primary }"
        );

        await Assert
            .That(text)
            .Contains("`Title` takes the name of the table \"titles\", which `Item` still has.")
            .And.DoesNotContain("drop titles")
            .And.DoesNotContain("'A Collection That Becomes An Entity'");
    }

    // #417: an entity that the migrations have already is not created again.
    [Test]
    public async Task An_entity_that_moves_to_the_table_of_a_collection_is_not_led_to_create_it()
    {
        var text = Created(
            [.. From(Titles), "module m; create entity Title { id: Int @primary }"],
            Head + "} @table(\"titles\") entity Title { id: Int @primary }"
        );

        await Assert
            .That(text)
            .Contains("`Title` takes the name of the table \"titles\", which `Item` still has.")
            .And.DoesNotContain("create @table")
            .And.DoesNotContain("'A Collection That Becomes An Entity'");
    }

    // The column of the key of the owner is named after it, so the rename goes to the table of the collection too.
    [Test]
    public async Task An_owner_renamed_by_hand_leaves_nothing_to_write()
    {
        var project = "module m; entity Thing { id: Int @primary; " + Titles + "}";

        var text = Created([.. From(Titles), "module m; rename entity Item to Thing"], project);

        await Assert.That(text).IsEqualTo("");
    }

    // A table that is left holds its name, whether it is that of an entity or of a collection.
    [Test]
    [Arguments(
        "create module m; create entity Item { id: Int @primary; titles: Map<String, String>(table: \"titles\") }",
        "module m; entity Titles { id: Int @primary }",
        "create entity Titles"
    )]
    [Arguments(
        "create module m; create entity Titles { id: Int @primary }; create entity Item { id: Int @primary }",
        "module m; entity Item { id: Int @primary; titles: Map<String, String>(table: \"titles\") }",
        "add titles"
    )]
    [Arguments(
        "create module m; create entity Item { id: Int @primary; titles: Map<String, String>(table: \"titles\") }",
        "module m; entity Item { id: Int @primary } entity Titles { id: Int @primary }",
        "create entity Titles"
    )]
    [Arguments(
        "create module m; create entity Item { id: Int @primary; titles: Map<String, String>(table: \"titles\") }; create entity Other { id: Int @primary }",
        "module m; entity Item { id: Int @primary } entity Other { id: Int @primary; names: Set<String>(table: \"titles\") }",
        "add names"
    )]
    public async Task A_table_that_is_left_is_not_taken_by_another(
        string before,
        string project,
        string refused
    )
    {
        var text = Created([before], project);

        await Assert.That(text).Contains("todo");
        await Assert.That(text).DoesNotContain(refused);
    }

    [Test]
    public async Task A_module_does_not_move_a_collection_table_onto_a_kept_table()
    {
        var text = Created(
            [
                "create module a @schema(\"x\"); create entity Item { id: Int @primary; titles: Set<String>(table: \"t\") }; "
                    + "create module b @schema(\"y\"); create entity T { id: Int @primary }",
            ],
            "module a @schema(\"y\"); entity Item { id: Int @primary; titles: Set<String>(table: \"t\") }"
        );

        await Assert.That(text).Contains("todo");
        await Assert.That(text).DoesNotContain("\nalter module a @schema(\"y\")");
    }

    [Test]
    public async Task A_member_that_leaves_a_record_is_left_to_a_person()
    {
        var text = Created(
            From("a: List<record { street: String; old: String?; }>(table: \"a\"); "),
            "module m; record A { street: String } entity Item { id: Int @primary; a: List<A>(table: \"a\") }"
        );

        await Assert.That(text).Contains("todo");
        await Assert.That(text).Contains("'old'");
        await Assert
            .That(
                text.Split('\n')
                    .Where(x =>
                        x.TrimStart().StartsWith("alter a:", System.StringComparison.Ordinal)
                    )
            )
            .IsEmpty();
    }

    // An `alter` would drop the column and add it again, empty.
    [Test]
    [Arguments("lo: Int?;", "low: Int? @column(\"lo\");")]
    [Arguments("lo: Int;", "low: Int @column(\"lo\");")]
    [Arguments("lo: Int @column(\"l\");", "low: Int @column(\"l\");")]
    public async Task A_member_of_a_struct_that_is_renamed_over_its_column_is_left_as_a_declare(
        string before,
        string after
    )
    {
        string[] history = From($"a: List<record {{ {before} }}>(table: \"a\"); ");

        var project =
            $"module m; record A {{ {after} }} entity Item {{ id: Int @primary; a: List<A>(table: \"a\") }}";

        var text = Created(history, project);

        var suggested =
            $"declare {{ alter entity Item {{ alter a: List<record {{ {after.TrimEnd(';')} }}>(table: \"a\") }} }} run {{ sql {{ SELECT 1 }} }}";

        await Assert.That(text).Contains("todo");
        await Assert.That(text).Contains($"`{suggested}`");
        await Assert.That(text).DoesNotContain("--allow-destructive");
        await Assert.That(Created([.. history, "module m; " + suggested], project)).IsEqualTo("");
    }

    [Test]
    [Arguments("tags: Set<String>;", "tags: Set<String>(table: \"tags\");")]
    [Arguments("tags: Set<String>(table: \"tags\");", "tags: Set<String>;")]
    [Arguments("tags: String;", "tags: Set<String>(table: \"tags\");")]
    public async Task Between_a_column_and_a_table_nothing_is_written(string before, string after)
    {
        var project = Project(Head + after + " }");

        var plan = MigrationPlanner.Plan(
            Replayed(From(before)),
            SchemaShape.Of(project.Modules, NamingConvention.SnakeCase),
            NamingConvention.SnakeCase,
            project.Extensions
        );

        await Assert.That(plan.Refused.Select(x => x.Descriptor.Id)).IsEquivalentTo(["ORM418"]);
        await Assert.That(plan.Refused[0].Message).Contains("m.Item.tags");
    }
}
