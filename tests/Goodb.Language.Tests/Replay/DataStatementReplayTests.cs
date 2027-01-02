using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// 031, "Data statements": judged against the schema as it is at its line, by the rules of a mutation (ORM239).
public sealed class DataStatementReplayTests
{
    private const string Shop = """
        create module shop
        create entity Customer {
          id: Int @primary
          phone: String?
          mail: String
          version: Int @concurrency
        }
        """;

    // 077: a data statement is judged for the databases that the project runs on, as what it is over is.
    [Test]
    [Arguments(
        "insert Item i matched by i.code where i.price * 2 > 10 { i.id = 1; i.code = \"a\"; i.price = 9 } "
            + "else discard"
    )]
    [Arguments(
        "insert Item i matched by i.id, i.code where i.price > 10 { i.id = 1; i.code = \"a\"; i.price = 9 } "
            + "else discard"
    )]
    [Arguments("update Item i where lower(i.code) == \"a\" set { i.price = 1 }")]
    public async Task A_statement_is_judged_for_PostgreSQL_alone(string statement)
    {
        const string item = """
            create module shop
            create entity Item {
              id: Int @primary
              code: String
              price: Decimal

              rules {
                unique(code, where: price * 2 > 10)
                unique(id, code, where: price > 10)
              }
            }
            """;

        var said = Replayed.Said(
            Replayed.Run(TargetDatabase.PostgreSql, item, "module shop\n" + statement)
        );

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    // 123: a migration reads no session, and a member may have the name.
    [Test]
    [Arguments("delete Visit v where v.session.id == 1")]
    [Arguments("update Visit v where v.session.id == 1 set { v.seen = v.session.id }")]
    public async Task A_statement_reads_a_member_named_session(string statement)
    {
        var said = Replayed.Said(
            """
            create module shop
            create entity Meeting { id: Int @primary }
            create entity Visit { id: Int @primary; seen: Int?; session: Meeting }
            """,
            "module shop\n" + statement
        );

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    // 049: the entity of a statement may be of another module, written with it.
    [Test]
    public async Task A_statement_names_an_entity_of_another_module_with_it()
    {
        var said = Replayed.Said(
            "create module platform; create entity Operator { id: Int @primary; name: String }",
            "create module kitchen; create entity Operator { id: Int @primary }",
            """
            module kitchen
            create entity Other { id: Int @primary }
            insert platform.Operator o { o.id = 1; o.name = "a" }
            update platform.Operator o where o.id == 1 set { o.name = "b" }
            delete platform.Operator o where o.id == 1
            """
        );

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_statement_that_fits_says_nothing()
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            insert Customer c { c.id = 1; c.mail = "a@b" }
            update Customer c where c.phone is null set { c.phone = ""; c.mail += "!" }
            delete Customer c where c.id == 2
            """
        );

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_statement_is_held_to_the_schema_at_its_line_not_to_that_of_today()
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            update Customer c where c.id == 1 set { c.mail = "x" }
            alter entity Customer { rename mail to email }
            update Customer c where c.id == 1 set { c.email = "y" }
            """,
            "module shop; rename entity Customer to Client"
        );

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_member_that_an_earlier_line_dropped_is_ORM239_with_its_place()
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            alter entity Customer { drop phone }
            update Customer c where c.id == 1 set { c.phone = "1" }
            """
        );

        await Assert.That(said).StartsWith("ORM239 0002(3,");
        await Assert.That(said).Contains("phone");
        await Assert.That(said).Contains("0002_m2 dropped it at line 2");
    }

    [Test]
    public async Task A_member_that_comes_later_is_not_there_yet()
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            delete Customer c where c.fax == "1"
            alter entity Customer { add fax: String? }
            """
        );

        await Assert.That(said).StartsWith("ORM239 0002(2,");
        await Assert.That(said).Contains("fax");
    }

    [Test]
    [Arguments("delete Order o where o.id == 1", "Order")]
    [Arguments("delete Customer c where c.id == id", "id")]
    [Arguments("insert Customer c { c.id = 1 }", "mail")]
    [Arguments("insert Customer c { c.id = \"a\"; c.mail = \"b\" }", "a")]
    [Arguments("insert Customer c { c.id = 1; c.mail = \"b\"; c.version = 1 }", "version")]
    [Arguments("delete Customer c where c.phone == std.nothing()", "nothing")]
    [Arguments(
        "delete Customer c where fold(c.mail) == \"a\" && reverse(c.mail) == \"a\"",
        "reverse"
    )]
    [Arguments("insert Customer c { c.id = 1; c.mail = \"a\0b\" }", "U+0000")]
    public async Task What_a_mutation_refuses_is_refused(string statement, string words)
    {
        var said = Replayed.Said(Shop, "module shop\n" + statement);

        await Assert.That(said).StartsWith("ORM239 0002(2,");
        await Assert.That(said).Contains(words);
    }

    // 105: which function a name is depends on what the module has declared at that line.
    [Test]
    [Arguments("", "trim(c.mail) == \"a\"", "")]
    [Arguments("", "trim(c.id) == 1", "takes a String")]
    [Arguments(
        "create function trim(value: String): String = \"f\"",
        "trim(c.mail) == \"a\"",
        "that of the language is 'std.trim(…)'"
    )]
    [Arguments("create function trim(value: Int): Int = \"f\"", "std.trim(c.mail) == \"a\"", "")]
    public async Task The_function_that_the_module_declares_comes_before_that_of_the_language(
        string declared,
        string condition,
        string refused
    )
    {
        var said = Replayed.Said(
            Shop + "\n" + declared,
            "module shop\ndelete Customer c where " + condition
        );

        await Assert.That(said.Length == 0).IsEqualTo(refused.Length == 0);
        await Assert.That(said).Contains(refused);
    }

    // 048: the statements of the items would be left out, and the migration applied in part.
    [Test]
    [Arguments("update Note n where n.id == 1 set { n.tags += \"a\" }")]
    [Arguments("update Note n where n.id == 1 set { n.tags -= \"a\" }")]
    public async Task A_write_to_a_collection_with_a_table_is_ORM239(string statement)
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            create entity Note { id: Int @primary; tags: Set<String>(table: "note_tags") }

            """ + statement
        );

        await Assert.That(said).StartsWith("ORM239 0002(3,");
        await Assert.That(said).Contains("a table of its own ('tags')");
    }

    [Test]
    public async Task A_data_statement_that_writes_or_compares_a_reference_with_a_literal_names_the_part_form()
    {
        const string Schema = """
            module app
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person? }
            """;

        var insertError = Replayed.Said(
            Schema,
            """
            module app
            insert Task t { t.id = 1; t.boss = 1 }
            """
        );

        await Assert.That(insertError).StartsWith("ORM239 0002(2,");
        await Assert.That(insertError).Contains("t.boss.id = …");
        await Assert.That(insertError).DoesNotContain("parameter");

        var compareError = Replayed.Said(
            Schema,
            """
            module app
            delete Task t where t.boss == 1
            """
        );

        await Assert.That(compareError).StartsWith("ORM239 0002(2,");
        await Assert.That(compareError).Contains("t.boss.id");
        await Assert.That(compareError).DoesNotContain("parameter");
    }

    // 434: a migration takes no parameter, so the message of a mutation would lead to another error.
    [Test]
    [Arguments(
        "n.tags = [\"a\", \"b\"]",
        "assign it in a 'sql' block, or add one value in each 'update', as in 'n.tags += \"a\"'",
        "n.tags += \"a\""
    )]
    [Arguments(
        "n.tags += [\"a\", \"b\"]",
        "write one value in each 'update', as in 'n.tags += \"a\"'",
        "n.tags += \"a\""
    )]
    [Arguments(
        "n.marks -= [-1, 2]",
        "write one value in each 'update', as in 'n.marks -= -1'",
        "n.marks -= -1"
    )]
    [Arguments(
        "n.tags = []",
        "assign it in a 'sql' block, or add one value in each 'update', as in 'n.tags += …'",
        null
    )]
    [Arguments(
        "n.marks = [1 + 1]",
        "assign it in a 'sql' block, or add one value in each 'update', as in 'n.marks += …'",
        null
    )]
    public async Task A_list_in_a_data_statement_is_told_what_a_migration_takes(
        string assignment,
        string instead,
        string? shown
    )
    {
        const string Before = """
            module shop
            create entity Note { id: Int @primary; tags: Set<String>; marks: List<Int> }

            """;

        var said = Replayed.Said(
            Shop,
            $"{Before}update Note n where n.id == 1 set {{ {assignment} }}"
        );

        await Assert.That(said).StartsWith("ORM230 0002(3,").And.EndsWith(instead);
        await Assert.That(said).DoesNotContain("declare a parameter");

        if (shown is not null)
        {
            await Assert
                .That(
                    Replayed.Said(Shop, $"{Before}update Note n where n.id == 1 set {{ {shown} }}")
                )
                .IsEmpty();
        }
    }

    [Test]
    public async Task What_an_entity_lacks_is_told_once_for_all_its_statements()
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            create entity Note { id: Int @primary; owner: Account }
            delete Note n where n.id == 1
            delete Note n where n.id == 2
            delete Note n where n.id == 3
            create entity Account { id: Int @primary }
            """
        );

        await Assert.That(said.Split("ORM236").Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task An_entity_that_reaches_one_that_is_not_there_yet_is_ORM236()
    {
        var said = Replayed.Said(
            Shop,
            """
            module shop
            create entity Note { id: Int @primary; owner: Account }
            delete Note n where n.id == 1
            create entity Account { id: Int @primary }
            """
        );

        await Assert.That(said).StartsWith("ORM236 0002(");
        await Assert.That(said).Contains("Account");
    }

    [Test]
    public async Task Two_entities_of_one_name_need_the_module()
    {
        var said = Replayed.Said(
            """
            create module a
            create entity X { id: Int @primary }
            create module b
            create entity X { id: Int @primary }
            create module c
            delete X x where x.id == 1
            """
        );

        await Assert.That(said).StartsWith("ORM239 0001(6,");
    }

    // A migration has no session, so no value of one is written by its statements.
    [Test]
    [Arguments("insert Note n { n.id = 1; n.owner = session.user }", 37)]
    [Arguments("insert Note n { n.id = 1; n.owner = \"u-\" + session.user }", 44)]
    [Arguments("update Note n where n.owner == session.user set { n.id = 2 }", 32)]
    [Arguments("update Note n where n.id == 1 set { n.owner = session.user }", 47)]
    [Arguments("delete Note n where n.id == 1 && (n.owner == session.user)", 46)]
    [Arguments(
        "insert Note n matched by n.id { n.id = 1; n.owner = \"a\" } else update { n.owner = session.user }",
        83
    )]
    public async Task A_session_value_that_is_written_is_ORM239_at_its_place(
        string statement,
        int column
    )
    {
        var said = Replayed.Said(
            """
            create module app
            create session user: String
            create entity Note { id: Int @primary; owner: String }
            """,
            "module app\n" + statement
        );

        await Assert.That(said).StartsWith($"ORM239 0002(2,{column}): ");
        await Assert.That(said).Contains("'session.user'");
        await Assert.That(said).Contains("a migration has no session");
    }
}
