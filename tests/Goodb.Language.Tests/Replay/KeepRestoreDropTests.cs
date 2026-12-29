using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// One test for each rule of "Keep, restore, drop" of spec 031 that the replay holds.
public sealed class KeepRestoreDropTests
{
    private const string Shop = """
        create module shop;

        create entity Coupon {
          id: Int @primary;
          code: String;
        }

        create entity Customer {
          id: Int @primary;
          mail: String @unique;
          phone: String?;
        }

        create entity Order {
          id: Int @primary;
          coupon: Coupon;
          customer: Customer;
        }
        """;

    // 049: an external entity is forgotten, and never kept.
    [Test]
    public async Task An_external_entity_is_not_kept()
    {
        var said = Replayed.Said(
            "create module shop; external entity Customer { id: Int @primary; }",
            "module shop; keep entity Customer;"
        );

        await Assert.That(said).Contains("'drop entity' forgets it");
    }

    [Test]
    public async Task The_column_of_a_kept_member_stays_with_the_unique_over_it_alone()
    {
        var state = Replayed.State(Shop, "alter entity Customer { keep mail; }");

        var column = state.Columns.Single();

        await Assert.That(column.Column).IsEqualTo("mail");
        await Assert.That(column.Type).IsEqualTo("String");
        await Assert.That(column.Uniques.Single()).IsEqualTo("customer_mail_key");
        await Assert.That(column.Target).IsNull();
        await Assert.That(column.Since).IsEqualTo("0002_m2");
        await Assert.That(Replayed.Sql(state)).DoesNotContain("mail");
    }

    [Test]
    public async Task The_foreign_key_of_a_kept_reference_is_removed()
    {
        var state = Replayed.State(Shop, "alter entity Order { keep coupon; }");

        var column = state.Columns.Single();

        await Assert.That(column.Column).IsEqualTo("coupon_id");
        await Assert.That(column.Type).IsEqualTo("Int");
        await Assert.That(column.Target!.Entity).IsEqualTo("shop.Coupon");
        await Assert.That(Replayed.Sql(state)).DoesNotContain("coupon_id");
    }

    [Test]
    public async Task Every_check_that_names_a_kept_member_and_every_unique_over_it_and_others_is_removed()
    {
        var state = Replayed.State(
            """
            create module shop;
            create             entity Customer {
              id: Int @primary @check(id > 0, name: "kept_one");
              mail: String? @check(phone != mail);
              phone: String? @min_length(3);

              rules {
                unique(phone, mail);
                check(phone is not null || mail is not null);
              }
            }
            """,
            "alter entity Customer { keep phone; }"
        );

        var sql = Replayed.Sql(state);

        await Assert.That(sql).DoesNotContain("phone");
        await Assert.That(sql).Contains("kept_one");
        await Assert.That(state.Columns.Single().Uniques).IsEmpty();
    }

    [Test]
    public async Task The_default_of_a_kept_member_stays()
    {
        var state = Replayed.State(
            """
            create module shop;
            create entity Customer {
              id: Int @primary;
              status: String @default("new");
              version: Int @concurrency;
            }
            """,
            "alter entity Customer { keep status; keep version; }"
        );

        await Assert.That(state.Columns[0].Default!.Text).IsEqualTo("new");
        await Assert.That(state.Columns[1].IsConcurrency).IsTrue();
    }

    [Test]
    public async Task A_hand_written_keep_of_a_key_member_is_refused()
    {
        var said = Replayed.Said(
            """
            create module shop;
            create entity Customer { id: Int @primary; name: String; }
            """,
            "alter entity Customer {\n  keep id;\n}"
        );

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0002(2,3): Customer.id is part of the primary key and cannot be kept: its column cannot be "
                    + "nullable. A change of key is written with 'declare'."
            );
    }

    [Test]
    public async Task A_kept_entity_keeps_its_table_and_has_no_foreign_key()
    {
        var state = Replayed.State(
            """
            create module shop;
            create entity Node { id: Int @primary; parent: Node?; label: String @unique; }
            create entity Leaf { id: Int @primary; }
            """,
            "keep entity Node;"
        );

        var kept = state.Entities.Single();

        await Assert.That(kept.Entity.Name).IsEqualTo("Node");
        await Assert.That(kept.References.Single().Target!.Entity).IsEqualTo("shop.Node");
        await Assert.That(kept.References.Single().Type).IsEqualTo("Int");
        await Assert.That(kept.Since).IsEqualTo("0002_m2");
        await Assert.That(Replayed.Sql(state)).DoesNotContain("node");
    }

    [Test]
    public async Task The_foreign_key_of_a_reference_in_the_key_of_a_kept_entity_is_removed_and_the_key_stays()
    {
        var state = Replayed.State(
            Shop,
            """
            create
            entity Item { order: Order; line: Int; rules { primary(order, line); } }
            """,
            "keep entity Item;"
        );

        var kept = state.Entities.Single();

        await Assert.That(kept.References.Single().Column).IsEqualTo("order_id");
        await Assert.That(kept.Entity.Constraints.Single().Targets).Contains("order");
    }

    [Test]
    public async Task A_live_entity_cannot_refer_to_a_kept_one()
    {
        var said = Replayed.Said(Shop, "keep entity Coupon;");

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0002(1,1): Order.coupon refers to Coupon, which is kept since 0002_m2: keep or drop the "
                    + "member too."
            );
    }

    [Test]
    public async Task Two_entities_that_refer_to_each_other_are_both_kept_and_then_dropped()
    {
        var state = Replayed.State(
            """
            create module shop;
            create entity Team { id: Int @primary; lead: User?; }
            create entity User { id: Int @primary; team: Team; }
            """,
            "keep entity Team;\nkeep entity User;",
            "drop entity Team;\ndrop entity User;"
        );

        await Assert.That(state.Entities).IsEmpty();
        await Assert.That(state.Columns).IsEmpty();
    }

    [Test]
    public async Task A_kept_module_keeps_each_of_its_entities_first()
    {
        var said = Replayed.Said(Shop, "keep module shop;");

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0002(1,13): Module 'shop' still has 'Coupon'; keep or drop its entities first."
            );

        var state = Replayed.State(
            Shop,
            "keep entity Order;\nkeep entity Customer;\nkeep entity Coupon;\nkeep module shop;"
        );

        await Assert.That(state.Modules).IsEmpty();
        await Assert.That(state.KeptModules.Single().Name).IsEqualTo("shop");
        await Assert.That(state.Entities.Count).IsEqualTo(3);
    }

    [Test]
    public async Task A_widening_of_the_key_of_the_target_leaves_a_kept_column_as_it_is()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Order { keep coupon; }",
            "alter entity Coupon { alter id: Long @primary; }"
        );

        await Assert.That(state.Columns.Single().Type).IsEqualTo("Int");
    }

    [Test]
    public async Task A_rename_of_the_target_of_a_kept_reference_is_followed()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Order { keep coupon; }",
            "alter entity Order { keep customer; }\nkeep entity Customer;",
            "rename entity Coupon to Voucher;",
            "rename module shop to store;"
        );

        await Assert
            .That(string.Join(",", state.Columns.Select(x => x.Target!.Entity)))
            .IsEqualTo("store.Voucher,store.Customer");

        await Assert.That(state.Columns[0].Module).IsEqualTo("store");
    }

    [Test]
    public async Task Once_the_target_is_dropped_a_new_entity_of_its_name_is_not_taken_for_it()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Order { keep coupon; }",
            "drop entity Coupon;",
            "create entity Coupon { id: Int @primary; }"
        );

        await Assert.That(state.Columns.Single().Target!.Entity).IsNull();

        var said = Replayed.Said(
            Shop,
            "alter entity Order { keep coupon; }",
            "drop entity Coupon;\ncreate entity Coupon { id: Int @primary; }",
            "alter entity Order { restore coupon: Coupon?; }"
        );

        await Assert
            .That(said)
            .StartsWith("ORM236 0004(1,22): Order.coupon referred to a Coupon that was dropped");
    }

    [Test]
    public async Task A_dropped_target_is_remembered_through_keeping_and_restoring_its_referrer()
    {
        var said = Replayed.Said(
            Shop,
            "alter entity Order { keep coupon; }",
            "drop entity Coupon;",
            "keep entity Order;",
            "restore entity Order;",
            "create entity Coupon { id: Int @primary; }",
            "alter entity Order { restore coupon: Coupon?; }"
        );

        await Assert
            .That(said)
            .StartsWith("ORM236 0007(1,22): Order.coupon referred to a Coupon that was dropped");
    }

    [Test]
    public async Task A_member_dropped_and_added_again_has_no_memory_of_the_target_it_lost()
    {
        var said = Replayed.Said(
            Shop,
            "alter entity Order { keep coupon; }",
            "drop entity Coupon;",
            "alter entity Order { drop coupon; }",
            "create entity Coupon { id: Int @primary; }",
            "alter entity Order { add coupon: Coupon?; }",
            "alter entity Order { keep coupon; }",
            "alter entity Order { restore coupon: Coupon?; }"
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    public async Task A_kept_column_names_its_target_after_it_is_dropped()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Order { keep coupon; }",
            "rename entity Coupon to Voucher;",
            "drop entity Voucher;"
        );

        var target = state.Columns.Single().Target!;

        await Assert.That(target.Name).IsEqualTo("Voucher");
        await Assert.That(target.Entity).IsNull();
    }

    [Test]
    public async Task A_kept_entity_takes_a_drop_of_a_member_and_no_other_change()
    {
        var said = Replayed.Said(
            Shop,
            "keep entity Order;",
            "alter entity Order { add note: String?; }"
        );

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0003(1,22): Entity 'Order' is kept since 0002_m2: it takes 'drop x;' and "
                    + "'remove constraint \"…\";' alone."
            );

        var state = Replayed.State(
            Shop,
            "keep entity Order;",
            "alter entity Order { drop coupon; remove constraint \"gone\"; }"
        );

        await Assert.That(state.Entities.Single().References.Single().Member).IsEqualTo("customer");

        await Assert
            .That(state.Entities.Single().Entity.References.Single().Name)
            .IsEqualTo("customer");
    }

    [Test]
    public async Task Restore_brings_a_member_back()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Customer { keep phone; }",
            "alter entity Customer { restore phone: String = \"\"; }"
        );

        await Assert.That(state.Columns).IsEmpty();
        await Assert.That(Replayed.Sql(state)).Contains("\"phone\" text NOT NULL");
    }

    [Test]
    public async Task Restore_of_a_reference_puts_the_foreign_key_back()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Order { keep coupon; }",
            "alter entity Order { restore coupon: Coupon?; }"
        );

        await Assert.That(Replayed.Sql(state)).Contains("order_coupon_id_fkey");
    }

    [Test]
    public async Task Restore_of_an_entity_puts_back_the_foreign_keys_of_its_members()
    {
        var state = Replayed.State(Shop, "keep entity Order;", "restore entity Order;");

        var sql = Replayed.Sql(state);

        await Assert.That(sql).Contains("order_coupon_id_fkey");
        await Assert.That(sql).Contains("order_customer_id_fkey");
        await Assert.That(state.Entities).IsEmpty();
    }

    [Test]
    public async Task A_restore_whose_target_is_not_in_the_schema_at_the_end_of_the_file_is_refused()
    {
        var said = Replayed.Said(
            Shop,
            "keep entity Order;\nkeep entity Coupon;",
            "restore entity Order;"
        );

        await Assert
            .That(said)
            .StartsWith("ORM236 0003(1,1): Order.coupon refers to Coupon, which is kept");

        var state = Replayed.State(
            Shop,
            "keep entity Order;\nkeep entity Coupon;",
            "restore entity Order;\nrestore entity Coupon;"
        );

        await Assert.That(state.Entities).IsEmpty();
    }

    [Test]
    public async Task A_restore_of_an_entity_whose_target_was_dropped_asks_for_the_drop_of_the_member()
    {
        var kept = "keep entity Order;\ndrop entity Coupon;";

        var said = Replayed.Said(Shop, kept, "restore entity Order;");

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0003(1,16): Order.coupon referred to an entity that was dropped; write "
                    + "'alter entity Order { drop coupon; }' above this line."
            );

        var state = Replayed.State(
            Shop,
            kept,
            "alter entity Order { drop coupon; }\nrestore entity Order;"
        );

        await Assert.That(Replayed.Sql(state)).Contains("order_customer_id_fkey");
    }

    [Test]
    public async Task An_add_of_a_member_that_has_the_name_of_a_kept_one_is_refused()
    {
        var said = Replayed.Said(
            Shop,
            "alter entity Customer { keep phone; }",
            "alter entity Customer { add phone: String?; }"
        );

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0003(1,25): Customer.phone is kept since 0002_m2; write 'restore phone: …;', or "
                    + "'drop phone;' and then 'add'."
            );
    }

    [Test]
    public async Task An_add_of_a_member_that_has_the_column_of_a_kept_one_is_refused()
    {
        var said = Replayed.Said(
            Shop,
            "alter entity Customer { keep phone; }",
            "alter entity Customer { add mobile: String? @column(\"PHONE\"); }"
        );

        await Assert
            .That(said)
            .StartsWith("ORM236 0003(1,25): The column 'PHONE' of Customer.mobile is kept");
    }

    [Test]
    public async Task Drop_deletes_a_live_or_a_kept_thing()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Customer { keep phone; }\nalter entity Order { keep coupon; }",
            "alter entity Customer { drop phone; drop mail; }\nalter entity Order { drop coupon; }\ndrop entity Coupon;"
        );

        await Assert.That(state.Columns).IsEmpty();
        await Assert.That(state.Modules.Single().Entities.Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_drop_module_comes_after_every_entity_of_it_was_dropped()
    {
        var said = Replayed.Said(Shop, "drop module shop;");

        await Assert.That(said).StartsWith("ORM236 0002(1,13): Module 'shop' still has 'Coupon'");

        var state = Replayed.State(
            Shop,
            "drop entity Order;\ndrop entity Coupon;\ndrop entity Customer;\ndrop module shop;"
        );

        await Assert.That(state).IsNotNull();
        await Assert.That(state.Modules).IsEmpty();
    }

    [Test]
    public async Task A_live_member_of_another_entity_stops_a_drop_entity_at_its_statement()
    {
        var said = Replayed.Said(Shop, "drop entity Coupon;\nalter entity Order { drop coupon; }");

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0002(1,13): Order.coupon still refers to Coupon; keep or drop it first."
            );
    }

    [Test]
    public async Task A_kept_column_does_not_stop_a_drop_entity()
    {
        var state = Replayed.State(
            Shop,
            "alter entity Order { keep coupon; }\ndrop entity Coupon;"
        );

        await Assert.That(state.Columns.Single().Column).IsEqualTo("coupon_id");
    }

    [Test]
    public async Task A_new_entity_over_the_table_of_a_kept_one_is_refused()
    {
        var said = Replayed.Said(
            Shop,
            "keep entity Order;",
            "create @table(\"order\") entity Purchase { id: Int @primary; }"
        );

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0003(1,31): 'Purchase' would have the table of the kept entity 'Order'."
            );
    }

    // 049: a target with the name of the entity, in another module, is not the entity itself.
    [Test]
    [Arguments("entity Person { name: String; parent: b.Person; }")]
    [Arguments("entity Person { id: Int; parent: b.Person; rules { primary(id, parent); } }")]
    public async Task An_entity_that_refers_to_another_of_its_name_is_kept(string person)
    {
        var said = Replayed.Said(
            "create module b; create entity Person { id: Int @primary; } create module a; create "
                + person,
            "module a; keep entity Person;"
        );

        await Assert.That(said).IsEmpty();
    }

    // 049: the table is of another project, which may do what it wants with the column.
    [Test]
    public async Task What_was_kept_of_an_entity_that_becomes_external_is_forgotten()
    {
        var state = Replayed.State(
            "create module shop; create entity Customer { id: Int @primary; mail: String @unique; }",
            "module shop; alter entity Customer { keep mail; }",
            "module shop; external entity Customer { id: Int @primary; address: String @column(\"mail\"); }",
            "module shop; adopt entity Customer { id: Int @primary; address: String @column(\"mail\"); }"
        );

        await Assert.That(state.Columns).IsEmpty();
    }

    [Test]
    public async Task What_was_kept_of_an_external_entity_is_forgotten_when_it_is_adopted()
    {
        var state = Replayed.State(
            "create module shop; external entity Customer { id: Int @primary; mail: String; }",
            "module shop; alter entity Customer { keep mail; }",
            "module shop; adopt entity Customer { id: Int @primary; address: String @column(\"mail\"); }"
        );

        await Assert.That(state.Columns).IsEmpty();
    }
}
