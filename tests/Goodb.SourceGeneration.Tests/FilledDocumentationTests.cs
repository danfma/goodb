using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>029 P-D: the documentation of a method says what its command did not write.</summary>
public sealed class FilledDocumentationTests
{
    private const string Schema = """
        module shop

        entity Order {
          id: Long @primary @generated
          created_at: DateTime @default(now())
          status: String @default("open")
          note: String @default("a <b> & \"c\"
        d")
          qty: Int @default(5)
          version: Int @concurrency
          total: Int
        }

        entity Line { id: Int @primary; order: Order; qty: Int @default(1) }

        function next(value: Int): Int = postgres::"app.next", sqlite::"next"

        entity Tag {
          id: Int @primary @default(next(1))
          kind: String @unique @default("a")
          mood: String @default("b")
          name: String
        }

        entity Plain { id: Int @primary; name: String }

        record NewPlain { id: Int; name: String }
        record NewOrder { total: Int }
        """;

    private const string Note = "<c>note</c> = \"a &lt;b&gt; &amp; \"c\"\\nd\"";

    [Test]
    public async Task An_insert_names_what_the_database_and_the_schema_fill()
    {
        var documentation = Documentation("mutation place() { insert Order o { o.total = 1 } }");

        await Assert
            .That(documentation)
            .IsEqualTo(
                "/// <summary>Filled by the database: <c>id</c>, <c>created_at</c> = now, "
                    + "<c>status</c> = \"open\", "
                    + Note
                    + ", <c>qty</c> = 5. Filled by the schema: <c>version</c> = 0.</summary>"
            );
    }

    // The insert looks for the row by it, and SQLite never reads the default of such a key (125).
    [Test]
    public async Task A_default_that_the_insert_writes_itself_is_filled_by_the_schema()
    {
        var documentation = Documentation(
            "mutation put(name: String) { insert Tag t matched by t.kind { t.name = name } else keep returning t }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo(
                "/// <summary>Filled by the database: <c>mood</c> = \"b\". "
                    + "Filled by the schema: <c>id</c> = next(1), <c>kind</c> = \"a\".</summary>"
            );
    }

    [Test]
    public async Task What_the_command_writes_is_not_listed()
    {
        var documentation = Documentation(
            "mutation import(id: Long) { insert Order o { overwrite o.id = id; overwrite o.version = 1; o.total = 1; o.status = \"x\"; o.note = \"y\"; o.qty = 1; o.created_at = now() } }"
        );

        await Assert.That(documentation).IsEmpty();
    }

    [Test]
    public async Task An_update_says_that_the_version_goes_up()
    {
        var documentation = Documentation(
            "mutation put() { update Order o where o.id == 1 set { o.total = 2 } }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo("/// <summary><c>version</c> is incremented.</summary>");
    }

    [Test]
    public async Task An_upsert_says_both_halves()
    {
        var documentation = Documentation(
            "mutation put() { insert Order o matched by o.id { overwrite o.id = 1; o.total = 1; o.status = \"x\"; o.note = \"y\"; o.qty = 1; o.created_at = now() } else update { o.total = 2 } }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo(
                "/// <summary>Filled by the schema: <c>version</c> = 0. On conflict, <c>version</c> is incremented.</summary>"
            );
    }

    [Test]
    public async Task Several_commands_are_told_apart_by_their_entity()
    {
        var documentation = Documentation(
            "mutation place() { with o = (insert Order x { x.total = 1; x.status = \"x\"; x.note = \"y\"; x.created_at = now() }); insert Line l { l.id = 1; l.order = o } }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo(
                "/// <summary>Filled by the database: <c>Order.id</c>, <c>Order.qty</c> = 5, <c>Line.qty</c> = 1. Filled by the schema: <c>Order.version</c> = 0.</summary>"
            );
    }

    [Test]
    public async Task A_member_filled_by_two_commands_is_named_once()
    {
        var documentation = Documentation(
            "mutation put() { with a = (update Order o where o.id == 1 set { o.total = 2 } returning one o.id); update Order p where p.id == a set { p.total = 3 } }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo("/// <summary><c>Order.version</c> is incremented.</summary>");
    }

    [Test]
    [Arguments("mutation m() { insert Plain p { p.id = 1; p.name = \"a\" } }")]
    [Arguments("mutation m() { delete Order o where o.id == 1 }")]
    [Arguments("mutation m() { update Plain p where p.id == 1 set { p.name = \"a\" } }")]
    public async Task Nothing_is_said_when_nothing_is_implicit(string unit)
    {
        await Assert.That(Documentation(unit)).IsEmpty();
    }

    [Test]
    public async Task A_method_of_a_group_is_documented_and_compiles()
    {
        var units = "group orders { mutation place() { insert Order o { o.total = 1 } } }";

        await Assert.That(Documentation(units)).Contains("Filled by the database");
        await Assert.That(Filled.CompileErrors(Schema, units)).IsEmpty();
    }

    [Test]
    public async Task A_list_insert_with_returning_says_that_the_order_is_not_guaranteed()
    {
        var plain = Documentation(
            "mutation add(items: List<NewPlain>) { insert Plain p from row in items { p.id = row.id; p.name = row.name } returning p }"
        );

        var filled = Documentation(
            "mutation place(items: List<NewOrder>) { insert Order o from row in items { o.total = row.total } returning o.id }"
        );

        await Assert
            .That(plain)
            .IsEqualTo(
                "/// <summary>The order of the rows is not guaranteed. Return the key to match them with the items.</summary>"
            );

        await Assert.That(filled).Contains("Filled by the database: <c>id</c>, ");

        await Assert
            .That(filled)
            .EndsWith(
                " The order of the rows is not guaranteed. Return the key to match them with the items.</summary>"
            );
    }

    [Test]
    public async Task A_list_insert_without_returning_does_not_mention_row_order()
    {
        var plain = Documentation(
            "mutation add(items: List<NewPlain>) { insert Plain p from row in items { p.id = row.id; p.name = row.name } }"
        );

        var filled = Documentation(
            "mutation place(items: List<NewOrder>) { insert Order o from row in items { o.total = row.total } }"
        );

        await Assert.That(plain).IsEmpty();
        await Assert.That(filled).DoesNotContain("order of the rows");
    }

    // The documentation of the generated method, which the binding of the entity has no part in.
    private static string Documentation(string unit)
    {
        var lines = Filled.Generated(Schema, unit).Split('\n').Select(x => x.Trim()).ToList();
        var method = lines.FindIndex(x => x.StartsWith("public async ", StringComparison.Ordinal));

        return lines[method - 1].StartsWith("///", StringComparison.Ordinal)
            ? lines[method - 1]
            : string.Empty;
    }
}
