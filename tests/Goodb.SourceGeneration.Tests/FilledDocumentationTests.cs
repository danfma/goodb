using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>029 P-D: the documentation of a method says what its command did not write.</summary>
public sealed class FilledDocumentationTests
{
    private const string Schema = """
        module shop;

        entity Order {
          @primary @generated id: Long;
          @default(std::now()) created_at: DateTime;
          @default("open") status: String;
          @default("a <b> & \"c\"
        d") note: String;
          @default(5) qty: Int;
          @concurrency version: Int;
          total: Int;
        }

        entity Line { @primary id: Int; order: Order; @default(1) qty: Int; }

        entity Plain { @primary id: Int; name: String; }
        """;

    private const string Note = "<c>note</c> = \"a &lt;b&gt; &amp; \"c\"\\nd\"";

    [Test]
    public async Task An_insert_names_what_the_database_and_the_schema_fill()
    {
        var documentation = Documentation("mutation place() { insert Order o { o.total = 1 } }");

        await Assert
            .That(documentation)
            .IsEqualTo(
                "/// <summary>Filled by the database: <c>id</c>. Filled by the schema: <c>created_at</c> = now, "
                    + "<c>status</c> = \"open\", "
                    + Note
                    + ", <c>qty</c> = 5, <c>version</c> = 0.</summary>"
            );
    }

    [Test]
    public async Task What_the_command_writes_is_not_listed()
    {
        var documentation = Documentation(
            "mutation import(id: Long) { insert Order o { overwrite o.id = id overwrite o.version = 1 o.total = 1 o.status = \"x\" o.note = \"y\" o.qty = 1 o.created_at = std::now() } }"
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
            "mutation put() { insert Order o { overwrite o.id = 1 o.total = 1 o.status = \"x\" o.note = \"y\" o.qty = 1 o.created_at = std::now() } on conflict (o.id) update { o.total = 2 } }"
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
            "mutation place() { with o = (insert Order x { x.total = 1 x.status = \"x\" x.note = \"y\" x.created_at = std::now() }) insert Line l { l.id = 1 l.order = o } }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo(
                "/// <summary>Filled by the database: <c>Order.id</c>. Filled by the schema: <c>Order.qty</c> = 5, <c>Order.version</c> = 0, <c>Line.qty</c> = 1.</summary>"
            );
    }

    [Test]
    public async Task A_member_filled_by_two_commands_is_named_once()
    {
        var documentation = Documentation(
            "mutation put() { with a = (update Order o where o.id == 1 set { o.total = 2 } returning o.id) update Order p where p.id == a set { p.total = 3 } }"
        );

        await Assert
            .That(documentation)
            .IsEqualTo("/// <summary><c>Order.version</c> is incremented.</summary>");
    }

    [Test]
    [Arguments("mutation m() { insert Plain p { p.id = 1 p.name = \"a\" } }")]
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
