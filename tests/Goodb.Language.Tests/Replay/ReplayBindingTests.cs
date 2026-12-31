using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// What a reference and a kept thing are stays theirs through renames and moves, and kept things are held to the
// rules of live ones.
public sealed class ReplayBindingTests
{
    private const string People = """
        create module shop
        create module crm
        create entity shop.Person { id: Int @primary }
        create entity shop.Customer { id: Int @primary; person: Person? }
        """;

    private const string Neighbors = """
        create module shop
        create module crm
        create entity shop.Person { id: Int @primary }
        create entity shop.Customer { id: Int @primary; person: Person }
        create entity shop.Order { id: Int @primary; person: shop.Person }
        create entity crm.Lead { id: Int @primary; person: shop.Person }
        """;

    private const string Users = """
        create module a
        create module b
        create module c
        create entity a.User { id: Int @primary }
        create entity a.Order { id: Int @primary; user: User }
        """;

    private const string Notes = """
        create module a
        create module b @schema("s2")
        create entity a.Note { id: Int @primary }
        create entity b.Note { id: Int @primary }
        """;

    private const string Tables = """
        create module m
        create entity A { id: Int @primary }
        create entity B { id: Int @primary }
        """;

    private const string TwoColumns = """
        create module m
        create entity E { id: Int @primary; a: String?; b: String? }
        """;

    private const string Named = """
        create module a @schema("s1")
        create module b @schema("s2")
        create entity a.N { id: Int @primary; x: Int? @unique(name: "k") }
        create entity b.M { id: Int @primary; y: Int? @unique(name: "k") }
        """;

    private const string Customers = """
        create module shop
        create entity Customer { id: Int @primary }
        create entity Order { id: Int @primary; customer: Customer }
        """;

    // After the rename of a module, a reference names a module only when its target is in another one, however it was
    // written before.
    [Test]
    public async Task A_renamed_module_is_written_in_the_references_that_name_it()
    {
        var state = Replayed.State(Neighbors, "rename module shop to store");

        var written = state.Modules.SelectMany(x =>
            x.Entities.SelectMany(e => e.References.Select(r => $"{e.Name}: {r.TargetEntity}"))
        );

        await Assert
            .That(string.Join(", ", written))
            .IsEqualTo("Customer: Person, Order: Person, Lead: store.Person");
    }

    [Test]
    public async Task A_state_between_two_moves_says_which_entity_a_reference_means()
    {
        var replay = Replayed.Run(
            "create module a\ncreate entity Customer { id: Int @primary }\n"
                + "create entity Client { id: Int @primary }\n"
                + "create entity Order { id: Int @primary; customer: Customer }\ncreate module b\n",
            "rename entity a.Customer to b.Client\nrename entity a.Order to b.Order\n"
        );

        var between = replay.Steps.First(x => x.File.Path.Contains("0002")).After;

        await Assert.That(replay.Diagnostics).IsEmpty();

        await Assert
            .That(string.Join(";", between.Targets.Select(x => $"{x.Owner}.{x.Member} {x.Target}")))
            .IsEqualTo("a.Order.customer b.Client");

        await Assert
            .That(
                string.Join(
                    ";",
                    replay.Final.Targets.Select(x => $"{x.Owner}.{x.Member} {x.Target}")
                )
            )
            .IsEqualTo("b.Order.customer b.Client");
    }

    [Test]
    public async Task A_reference_keeps_its_target_when_two_entities_move()
    {
        var state = Replayed.State(
            People,
            "rename entity shop.Person to crm.Customer\nrename entity shop.Customer to crm.Account"
        );

        await Assert
            .That(Replayed.Sql(state))
            .Contains("FOREIGN KEY (\"person_id\") REFERENCES \"crm\".\"customer\"");
    }

    [Test]
    public async Task A_new_entity_of_the_name_of_a_moved_target_is_not_taken_for_it()
    {
        var state = Replayed.State(
            Users,
            """
            rename entity a.User to b.User
            create entity a.User { id: Int @primary }
            rename entity a.User to c.User
            rename entity a.Order to c.Order
            """
        );

        await Assert.That(Replayed.Sql(state)).Contains("REFERENCES \"b\".\"user\"");
    }

    [Test]
    [Arguments("Client", "")]
    [Arguments(
        "Customer",
        "ORM236 0002(2,22): Order.customer refers to Customer, which is not in module 'shop'."
    )]
    public async Task A_restated_reference_is_written_with_the_name_its_target_has_now(
        string target,
        string expected
    )
    {
        var said = Replayed.Said(
            Customers,
            $"rename entity Customer to Client\nalter entity Order {{ alter customer: {target}? }}"
        );

        await Assert.That(said).IsEqualTo(expected);
    }

    [Test]
    public async Task A_restated_reference_stays_with_a_target_that_is_in_another_module_for_now()
    {
        var said = Replayed.Said(
            Users,
            """
            rename entity a.User to b.User
            alter entity a.Order { alter user: User? }
            rename entity a.Order to b.Order
            """
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    public async Task A_move_there_and_back_leaves_a_reference_as_it_was()
    {
        var said = Replayed.Said(
            People,
            "create entity crm.Person { id: Int @primary }",
            "rename entity shop.Customer to crm.Customer\nrename entity crm.Customer to shop.Customer"
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    [Arguments("keep entity a.Note\nalter module a @schema(\"s2\")")]
    [Arguments("alter module a @schema(\"s2\")\nkeep entity a.Note")]
    [Arguments("keep entity a.Note\nrename module a to s2")]
    [Arguments("rename module a to s2\nkeep entity s2.Note")]
    [Arguments("keep entity b.Note\nalter module a @schema(\"s2\")")]
    public async Task A_kept_table_does_not_become_that_of_another_entity(string migration)
    {
        var said = Replayed.Said(Notes, migration);

        await Assert.That(said).StartsWith("ORM236 0002(2,");
        await Assert.That(said).Contains("table of the kept entity");
    }

    [Test]
    [Arguments("alter @table(\"b\") entity A\nkeep entity A\nkeep entity B")]
    [Arguments("alter @table(\"b\") entity A\nkeep entity B")]
    public async Task Two_kept_entities_do_not_share_a_table(string migration)
    {
        var said = Replayed.Said(Tables, migration);

        await Assert.That(said).StartsWith("ORM236 0002(2,");
        await Assert.That(said).Contains("table of the kept entity");
    }

    [Test]
    [Arguments("alter entity E { alter a: String? @column(\"b\"); keep b }")]
    [Arguments("alter entity E { keep b; alter a: String? @column(\"b\") }")]
    [Arguments("alter entity E { alter a: String? @column(\"b\") }\nkeep entity E")]
    [Arguments(
        "alter entity E { add c: String?; keep c }\n"
            + "alter entity E { alter a: String? @column(\"b\") }\nkeep entity E"
    )]
    public async Task A_live_and_a_kept_member_do_not_share_a_column(string migration)
    {
        var said = Replayed.Said(TwoColumns, migration);

        await Assert.That(said).StartsWith("ORM236 0002(");
    }

    [Test]
    [Arguments("alter entity a.N { keep x }\nalter module a @schema(\"s2\")")]
    [Arguments("rename entity a.N to b.N\nalter entity b.N { keep x }")]
    [Arguments("alter entity a.N { keep x }\nrename entity a.N to b.N")]
    [Arguments("keep entity a.N\nalter module a @schema(\"s2\")")]
    public async Task A_kept_name_does_not_land_on_that_of_a_constraint_that_did_not_change(
        string migration
    )
    {
        var said = Replayed.Said(Named, migration);

        await Assert.That(said).StartsWith("ORM032 0002(2,");
    }

    [Test]
    public async Task Every_unique_over_a_kept_member_alone_keeps_its_name()
    {
        var said = Replayed.Said(
            "create module m\ncreate entity O { id: Int @primary; c: Int? @unique @unique(name: \"x_key\") }",
            "alter entity O { keep c }",
            "alter entity O { add d: Int? @unique(name: \"x_key\") }"
        );

        await Assert.That(said).StartsWith("ORM032 0003(");
    }

    [Test]
    public async Task The_reference_of_a_kept_entity_follows_the_renames_of_its_target()
    {
        var said = Replayed.Said(
            Users,
            """
            keep entity a.Order
            rename entity a.User to b.User
            rename entity b.User to a.Client
            restore entity a.Order
            """
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    [Arguments("rename entity a.User to b.User\nalter entity a.Order { keep user }")]
    [Arguments("rename entity a.User to b.User\nkeep entity a.Order")]
    public async Task A_reference_to_a_target_that_moved_can_be_kept(string migration)
    {
        var state = Replayed.State(Users, migration);

        var target =
            state.Columns.Count > 0
                ? state.Columns[0].Target
                : state.Entities[0].References[0].Target;

        await Assert.That(target!.Entity).IsEqualTo("b.User");
    }

    [Test]
    public async Task The_name_of_a_constraint_removed_from_a_kept_entity_is_free()
    {
        var said = Replayed.Said(
            """
            create module m
            create entity U { id: Int @primary }
            create entity O { id: Int @primary; u: U @unique(name: "one_u") }
            """,
            "keep entity O",
            "alter entity O { remove constraint \"one_u\" }",
            "create entity P { id: Int @primary; c: Int @unique(name: \"one_u\") }"
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    public async Task An_error_about_an_entity_is_said_at_its_statement_and_not_at_that_of_a_target()
    {
        var said = Replayed.Said(
            """
            create module m
            create entity A { id: Int @primary; xmin: Int; b: B? }
            create entity B { id: Int @primary }
            """
        );

        await Assert.That(said).StartsWith("ORM116 0001(2,");
    }

    [Test]
    public async Task An_error_about_a_target_is_said_at_the_statement_of_the_target()
    {
        var said = Replayed.Said(
            """
            create module m
            create entity A { id: Int @primary; b: B? }
            create entity B { name: Int }
            """
        );

        await Assert.That(said).StartsWith("ORM166 0001(3,");
    }

    [Test]
    [Arguments(
        "create entity Customer { id: Int @primary }\nalter entity Order { restore customer: Customer? }"
    )]
    [Arguments(
        "alter entity Order { restore customer: Customer? }\ncreate entity Customer { id: Int @primary }"
    )]
    public async Task A_kept_reference_is_not_restored_to_another_entity(string migration)
    {
        var said = Replayed.Said(
            Customers,
            "alter entity Order { keep customer }\nrename entity Customer to Client",
            migration
        );

        await Assert.That(said).StartsWith("ORM236 0003(");
        await Assert.That(said).Contains("shop.Client");
    }

    [Test]
    public async Task A_kept_reference_is_restored_under_the_name_of_its_target()
    {
        var state = Replayed.State(
            Customers,
            "alter entity Order { keep customer }\nrename entity Customer to Client",
            "create entity Customer { id: Int @primary }\nalter entity Order { restore customer: Client? }"
        );

        await Assert
            .That(Replayed.Sql(state))
            .Contains("FOREIGN KEY (\"customer_id\") REFERENCES \"shop\".\"client\"");
    }

    [Test]
    public async Task A_reference_whose_target_was_dropped_is_not_restored_to_an_entity()
    {
        var said = Replayed.Said(
            Customers,
            "alter entity Order { keep customer }\nrename entity Customer to Client",
            "drop entity Client",
            "create entity Customer { id: Int @primary }\nalter entity Order { restore customer: Customer? }"
        );

        await Assert.That(said).StartsWith("ORM236 0004(2,");
    }

    // The statements in 'run' gave the column the keys of the new entity.
    [Test]
    [Arguments("rename entity Customer to Client")]
    [Arguments("drop entity Customer")]
    public async Task A_declare_says_that_a_kept_reference_is_of_another_entity(string change)
    {
        var state = Replayed.State(
            Customers,
            $"alter entity Order {{ keep customer }}\n{change}",
            """
            create entity Customer { id: Int @primary }
            declare { alter entity Order { restore customer: Customer? } } run {}
            """,
            "rename entity Customer to Buyer"
        );

        await Assert
            .That(Replayed.Sql(state))
            .Contains("FOREIGN KEY (\"customer_id\") REFERENCES \"shop\".\"buyer\"");
    }

    [Test]
    [Arguments("ORM031", "alter entity E { add unique(id, z) }\nkeep entity E")]
    [Arguments("ORM116", "alter entity E { add xmin: Int? }\nkeep entity E")]
    [Arguments("ORM116", "alter entity E { add xmin: Int?; keep xmin }")]
    public async Task What_is_kept_is_held_to_the_rules_of_a_schema(string code, string migration)
    {
        var said = Replayed.Said(TwoColumns, migration);

        await Assert.That(said).StartsWith($"{code} 0002(");
    }

    // 095: 'xmin' is a column of the system on PostgreSQL alone.
    [Test]
    [Arguments("alter entity E { add xmin: Int? }\nkeep entity E")]
    [Arguments("alter entity E { add xmin: Int?; keep xmin }")]
    [Arguments("alter entity E { add o: E? @column(\"xmin\"); keep o }")]
    public async Task What_only_SQLite_holds_is_kept_there(string migration)
    {
        var (result, target) = MigrationReplay.RunWhereverItHolds(
            Replayed.Files(TwoColumns, migration),
            NamingConvention.SnakeCase
        );

        await Assert.That(Replayed.Said(result)).IsEmpty();
        await Assert.That(target).IsEqualTo(TargetDatabase.Sqlite);
    }

    [Test]
    [Arguments(
        "alter entity E { add unique(a, name: \"x\"); add unique(b, name: \"x\") }\nkeep entity E"
    )]
    [Arguments(
        "alter entity E { add unique(a, name: \"x\"); add check(id > 0, name: \"x\") }\nkeep entity E"
    )]
    [Arguments(
        "alter entity E { alter a: String? @unique(name: \"x\"); alter b: String? @unique(name: \"x\"); "
            + "keep a; keep b }"
    )]
    public async Task Two_kept_things_do_not_share_a_name(string migration)
    {
        var said = Replayed.Said(TwoColumns, migration);

        await Assert.That(said).StartsWith("ORM032 0002(");
    }

    // A column may be called what the name of a table or of a key is told apart by.
    [Test]
    [Arguments("key: Int @unique(name: \"e_pkey\");")]
    [Arguments("table: Int @unique(name: \"e\");")]
    public async Task A_kept_name_is_not_one_with_another_thing_because_of_the_name_of_a_column(
        string member
    )
    {
        var said = Replayed.Said(
            $"create module m\ncreate entity E {{ id: Int @primary; {member} }}\nkeep entity E"
        );

        await Assert.That(said).StartsWith("ORM032 0001(");
    }

    [Test]
    [Arguments("alter entity E { add k: K? @column(\"xmin\"); keep k }")]
    [Arguments("alter entity E { add k: K? @column(\"xmin\") }\nkeep entity E")]
    public async Task A_kept_reference_is_held_to_the_rules_of_a_schema(string migration)
    {
        var said = Replayed.Said(TwoColumns, "create entity K { id: Int @primary }\n" + migration);

        await Assert.That(said).StartsWith("ORM116 0002(");
    }

    [Test]
    public async Task A_member_with_a_check_that_names_another_can_be_kept()
    {
        var said = Replayed.Said(
            "create module m\ncreate entity O { id: Int @primary; a: Int?; b: Int? @check(b > a, name: \"k\") }",
            "alter entity O { keep b }"
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    [Arguments("create module m\ncreate entity O { id: Int @primary @check(id > 0, name: \"o\") }")]
    [Arguments(
        "create module m\ncreate entity O { id: Int @primary; n: Int? @check(n > 0, name: \"o\") }"
    )]
    public async Task A_check_named_as_its_table_can_be_kept_with_it(string start)
    {
        var said = Replayed.Said(start, "keep entity O");

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    public async Task A_kept_concurrency_member_is_held_to_its_type()
    {
        var said = Replayed.Said(
            TwoColumns,
            "alter entity E { add v: String @concurrency; keep v }"
        );

        await Assert.That(said).StartsWith("ORM030 0002(");
    }
}
