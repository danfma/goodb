using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// ORM236: a statement that does not fit the schema at its point, with file, line and column.
public sealed class StatementRefusalTests
{
    private const string Shop = """
        create module shop;

        create entity Customer {
          id: Int @primary;
          mail: String;
          fax: String?;
        }

        create entity Order {
          id: Int @primary;
          customer: Customer;
        }
        """;

    [Test]
    [Arguments("create module shop;", "(1,15): Module 'shop' already exists.")]
    [Arguments(
        "alter module none;",
        "(1,14): There is no module 'none'; 'create module none;' makes it."
    )]
    [Arguments(
        "alter module shop { remove @schema; }",
        "(1,14): Module 'shop' has no '@schema' to remove."
    )]
    [Arguments(
        "rename module none to other;",
        "(1,15): There is no module 'none'; 'create module none;' makes it."
    )]
    [Arguments("restore module shop;", "(1,16): There is no kept module 'shop' to restore.")]
    [Arguments("drop module none;", "(1,13): There is no module 'none' to drop.")]
    [Arguments(
        "module none;\ncreate entity X { id: Int @primary; }",
        "(2,15): There is no module 'none'; 'create module none;' makes it."
    )]
    [Arguments(
        "create entity Customer { id: Int @primary; }",
        "(1,15): Entity 'Customer' already exists; 0001_m1 added it at line 3."
    )]
    [Arguments(
        "create entity X { id: Int @primary; a: Int; a: String; }",
        "(1,45): X has 'a' twice."
    )]
    [Arguments("alter entity Nobody;", "(1,14): There is no entity 'Nobody' in module 'shop'.")]
    [Arguments(
        "rename entity Customer to Order;",
        "(1,27): Entity 'Order' already exists; 0001_m1 added it at line 9."
    )]
    [Arguments(
        "rename entity Customer to Customer;",
        "(1,27): Entity 'Customer' already exists; 0001_m1 added it at line 3."
    )]
    [Arguments(
        "rename entity Customer to none.Client;",
        "(1,27): There is no module 'none'; 'create module none;' makes it."
    )]
    [Arguments(
        "restore entity Customer;",
        "(1,16): Entity 'Customer' is not kept; there is nothing to restore."
    )]
    [Arguments(
        "drop entity Customer;",
        "(1,13): Order.customer still refers to Customer; keep or drop it first."
    )]
    [Arguments(
        "alter entity Customer { add mail: String; }",
        "(1,25): Customer already has 'mail'; 0001_m1 added it at line 3."
    )]
    [Arguments(
        "alter entity Customer { add email: String @column(\"mail\"); }",
        "(1,25): The column 'mail' of Customer.email is that of 'mail' at this point."
    )]
    [Arguments(
        "alter entity Customer { alter phone: String; }",
        "(1,25): Customer has no member 'phone'."
    )]
    [Arguments(
        "alter entity Customer { restore mail: String; }",
        "(1,25): Customer.mail is not kept; there is nothing to restore."
    )]
    [Arguments(
        "alter entity Customer { rename mail to fax; }",
        "(1,25): Customer already has 'fax'; 0001_m1 added it at line 3."
    )]
    [Arguments(
        "alter entity Customer { rename phone to other; }",
        "(1,25): Customer has no member 'phone'."
    )]
    [Arguments("alter entity Customer { keep phone; }", "(1,25): Customer has no member 'phone'.")]
    [Arguments(
        "alter entity Customer { drop fax; drop fax; }",
        "(1,35): Customer has no member 'fax'; 0002_m2 dropped it at line 1."
    )]
    [Arguments(
        "alter entity Customer { keep fax; keep fax; }",
        "(1,35): Customer.fax is kept since 0002_m2; write 'restore' first."
    )]
    [Arguments(
        "alter entity Customer { keep fax; rename mail to fax; }",
        "(1,35): Customer.fax has a column that is kept since 0002_m2; drop it first."
    )]
    [Arguments(
        "alter entity Customer { keep fax; alter mail: String @column(\"fax\"); }",
        "(1,35): The column 'fax' of Customer.mail is kept, for 'fax', since 0002_m2; write 'restore', or 'drop fax;' first."
    )]
    [Arguments(
        "alter entity Customer { drop id; }",
        "(1,25): Customer.id is part of the primary key; a change of key is written with 'declare'."
    )]
    [Arguments(
        "alter entity Customer { remove @unique(mail); }",
        "(1,25): Customer has no '@unique(mail)'."
    )]
    [Arguments(
        "alter entity Customer { remove @primary(mail); }",
        "(1,25): Customer has no '@primary(mail)'."
    )]
    [Arguments(
        "alter entity Customer { remove @check(name: \"x\"); }",
        "(1,25): Customer has no '@check' named \"x\"."
    )]
    [Arguments(
        "alter entity Customer { remove @table; }",
        "(1,25): Customer has no '@table' to remove."
    )]
    [Arguments(
        "alter entity Customer { remove constraint \"customer_pkey\"; }",
        "(1,25): \"customer_pkey\" is the primary key of Customer; a change of key is written with 'declare'."
    )]
    [Arguments(
        "alter entity Order { remove constraint \"order_customer_id_fkey\"; }",
        "(1,22): \"order_customer_id_fkey\" is the foreign key of Order.customer, which goes with the member: keep or drop it."
    )]
    [Arguments(
        "alter entity Order { add seller: Seller; }",
        "(1,22): Order.seller refers to Seller, which is not in module 'shop'."
    )]
    public async Task Refuses(string statement, string expected)
    {
        var said = Replayed.Said(Shop, statement);

        await Assert.That(said).IsEqualTo("ORM236 0002" + expected);
    }

    [Test]
    public async Task Refuses_a_name_without_a_module_while_there_are_two()
    {
        var said = Replayed.Said(Shop, "create module other;", "alter entity Customer;");

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0003(1,14): Which module is 'Customer' of? Write 'module …;', or 'module.Customer'."
            );
    }

    [Test]
    public async Task Refuses_an_entity_before_any_module()
    {
        var said = Replayed.Said("create entity X { id: Int @primary; }");

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0001(1,15): There is no module for 'X'; write 'create module …;' first."
            );
    }

    [Test]
    public async Task Refuses_a_reference_across_modules()
    {
        var said = Replayed.Said(
            Shop,
            "create module other;\ncreate entity Note { id: Int @primary; about: Customer; }"
        );

        await Assert
            .That(said)
            .IsEqualTo(
                "ORM236 0002(2,1): Note.about refers to Customer, which is not in module 'other'."
            );
    }

    [Test]
    public async Task Refuses_a_move_that_would_change_what_a_reference_means()
    {
        var said = Replayed.Said(
            Shop,
            "create module other;\nmodule other;\ncreate entity Customer { id: Int @primary; }",
            "rename entity shop.Order to other.Order;"
        );

        await Assert
            .That(said)
            .StartsWith(
                "ORM236 0003(1,1): Order.customer referred to shop.Customer, and its name now means another"
            );
    }

    [Test]
    public async Task Refuses_a_move_that_leaves_a_reference_behind()
    {
        var said = Replayed.Said(
            Shop,
            "create module other;",
            "rename entity shop.Customer to other.Customer;\ncreate entity shop.Customer { id: Int @primary; }"
        );

        await Assert
            .That(said)
            .StartsWith(
                "ORM236 0003(2,1): Order.customer referred to other.Customer, and its name"
            );
    }

    [Test]
    public async Task Moves_entities_that_refer_to_each_other_one_after_the_other()
    {
        var state = Replayed.State(
            Shop,
            "create module other;",
            "rename entity shop.Order to other.Purchase;\nrename entity shop.Customer to other.Client;"
        );

        await Assert.That(Replayed.Sql(state)).Contains("\"other\".\"purchase\"");
        await Assert.That(Replayed.Sql(state)).Contains("REFERENCES \"other\".\"client\"");
    }

    [Test]
    public async Task Stops_after_the_first_migration_that_is_refused()
    {
        var said = Replayed.Said(Shop, "alter entity Nobody;", "alter entity AlsoNobody;");

        await Assert
            .That(said)
            .IsEqualTo("ORM236 0002(1,14): There is no entity 'Nobody' in module 'shop'.");
    }

    // The SQL of a statement runs, whatever a later one of its file takes away again.
    [Test]
    [Arguments(
        "alter entity Customer { add @unique(mail, mail); }\nalter entity Customer { keep mail; }"
    )]
    [Arguments("create @unique(a, a) entity X { id: Int @primary; a: Int; }\ndrop entity X;")]
    public async Task A_member_named_twice_is_refused_at_its_statement(string migration)
    {
        var said = Replayed.Said(Replayed.Run(Shop, migration));

        await Assert.That(said).StartsWith("ORM036 0002(1,");
        await Assert.That(said).DoesNotContain("\n");
    }
}
