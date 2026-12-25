using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>@default</c> (029 P-C): what it takes, and the statements that fill it in.</summary>
public sealed class DefaultValueTests
{
    private const string Schema = """
        module shop;

        entity Order {
          @primary id: Int;
          @default("open") status: String;
          @default(std::now()) created_at: DateTime;
          @default(1.50) price: Decimal;
          @default("maybe") note: String?;
          total: Int;
        }
        """;

    [Test]
    [Arguments("String", "\"a\"")]
    [Arguments("Char", "\"a\"")]
    [Arguments("Byte", "200")]
    [Arguments("Short", "-3")]
    [Arguments("Int", "5")]
    [Arguments("Long", "-9223372036854775808")]
    [Arguments("Float", "0.1")]
    [Arguments("Double", "2.5")]
    [Arguments("Decimal", "1.50")]
    [Arguments("Decimal", "\"1.50\"")]
    [Arguments("Bool", "true")]
    [Arguments("Uuid", "\"0f8fad5b-d9cb-469f-a165-70867728950e\"")]
    [Arguments("DateTime", "\"2024-01-02T03:04:05Z\"")]
    [Arguments("DateTime", "std::now()")]
    [Arguments("LocalDateTime", "\"2024-01-02T03:04:05\"")]
    [Arguments("Date", "\"2024-01-02\"")]
    [Arguments("Time", "\"13:45\"")]
    [Arguments("Json", "\"{}\"")]
    [Arguments("JsonText", "\"[1]\"")]
    public async Task A_literal_of_the_type_of_the_member_is_taken(string type, string value)
    {
        var schema = $"module d; entity E {{ @primary id: Int; @default({value}) v: {type}; }}";
        var units = "mutation m() { insert E e { e.id = 1 } }";

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, units)).IsEmpty();
    }

    [Test]
    [Arguments("Int", "\"5\"", "ORM058")]
    [Arguments("Int", "1.5", "ORM058")]
    [Arguments("Byte", "300", "ORM058")]
    [Arguments("Byte", "-1", "ORM058")]
    [Arguments("Short", "40000", "ORM058")]
    [Arguments("String", "open", "ORM058")]
    [Arguments("String", "1", "ORM058")]
    [Arguments("Char", "\"ab\"", "ORM058")]
    [Arguments("Bool", "1", "ORM058")]
    [Arguments("Float", "1000000000000000000000000000000000000000", "ORM058")]
    [Arguments("Json", "\"{\"", "ORM058")]
    [Arguments("JsonText", "\"nope\"", "ORM058")]
    [Arguments("JsonText", "123", "ORM058")]
    [Arguments("JsonText", "true", "ORM058")]
    [Arguments("JsonText", "null", "ORM058")]
    [Arguments("Uuid", "\"x\"", "ORM058")]
    [Arguments("Date", "\"2024-13-01\"", "ORM058")]
    [Arguments("Decimal", "\"many\"", "ORM047")]
    [Arguments("DateTime", "\"2024-01-02T03:04:05\"", "ORM046")]
    [Arguments("LocalDateTime", "std::now()", "ORM156")]
    [Arguments("String", "std::now()", "ORM156")]
    [Arguments("Date", "std::now()", "ORM156")]
    [Arguments("String", "null", "ORM058")]
    public async Task A_value_of_another_type_is_refused(string type, string value, string id)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ @primary id: Int; @default({value}) v: {type}; }}"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0].Split(' ')[0]).IsEqualTo(id);
    }

    [Test]
    [Arguments("Int", "\"abc\"", "ORM058")]
    [Arguments("Long", "1.5", "ORM058")]
    [Arguments("Float", "\"x\"", "ORM058")]
    [Arguments("Double", "\"x\"", "ORM058")]
    [Arguments("Decimal", "\"many\"", "ORM047")]
    [Arguments("Date", "\"x\"", "ORM058")]
    public async Task A_refused_value_does_not_stop_the_generator(
        string type,
        string value,
        string id
    )
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ @primary id: Int; @default({value}) v: {type}; }}",
            "mutation add() { insert E e { e.id = 1 } }"
        );

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0])).IsEquivalentTo([id]);
    }

    [Test]
    [Arguments("@primary @default(1) id: Int;", "ORM156")]
    [Arguments("@primary @generated @default(1) id: Int;", "ORM156")]
    [Arguments("@primary id: Int; @concurrency @default(1) v: Int;", "ORM156")]
    [Arguments("@primary id: Int; @default(1) other: E?;", "ORM036")]
    [Arguments("@primary id: Int; @default(1) others: Set<E>;", "ORM036")]
    [Arguments("@primary id: Int; @default v: Int;", "ORM109")]
    [Arguments("@primary id: Int; @default() v: Int;", "ORM109")]
    [Arguments("@primary id: Int; @default(1, 2) v: Int;", "ORM109")]
    [Arguments("@primary id: Int; @default(1, name: \"x\") v: Int;", "ORM109")]
    [Arguments("@primary id: Int; @default(1) @default(2) v: Int;", "ORM107")]
    public async Task It_is_refused_where_it_cannot_fill(string members, string id)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {members} }}");

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0])).Contains(id);
    }

    [Test]
    public async Task A_part_of_a_key_takes_none()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; @primary(a, b) entity E { @default(1) a: Int; b: Int; }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM156 ");
    }

    [Test]
    public async Task A_scalar_takes_none()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; @default(1) scalar N extending Int; entity E { @primary id: N; }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM036 ");
    }

    [Test]
    public async Task An_insert_writes_what_it_leaves_out_and_nothing_else()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation add() { insert Order o { o.id = 1 o.total = 2 o.status = \"new\" } }"
        );

        await Assert
            .That(generated)
            .Contains(
                "(\"id\", \"total\", \"status\", \"created_at\", \"price\", \"note\") VALUES ($1, $2, $3, now(), '1.50', 'maybe')"
            );
        await Assert
            .That(generated)
            .Contains(
                "VALUES (@p1, @p2, @p3, strftime('%Y-%m-%d %H:%M:%f000', 'now'), '1.50', 'maybe')"
            );
    }

    [Test]
    public async Task An_explicit_null_is_written_as_it_is()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation add(note: String) { insert Order o { o.id = 1 o.total = 2 o.note = note } }"
        );

        await Assert.That(generated).DoesNotContain("'maybe')");
        await Assert.That(generated).Contains("now(), '1.50')");
    }

    [Test]
    public async Task An_update_leaves_a_default_member_alone()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation put() { insert Order o { o.id = 1 o.total = 2 } on conflict (o.id) update { o.total = 3 } }"
        );

        await Assert.That(generated).Contains("DO UPDATE SET \"total\" = $3");
        await Assert.That(generated).DoesNotContain("SET \"status\"");
    }

    [Test]
    public async Task The_column_has_the_value_as_its_default()
    {
        var generated = Filled.Generated(Schema, string.Empty);

        await Assert.That(generated).Contains("\"status\" text NOT NULL DEFAULT 'open'");
        await Assert.That(generated).Contains("\"price\" numeric NOT NULL DEFAULT '1.50'");
        await Assert.That(generated).Contains("\"created_at\" timestamptz NOT NULL DEFAULT now()");
        await Assert
            .That(generated)
            .Contains(
                "\"created_at\" TEXT NOT NULL DEFAULT (strftime('%Y-%m-%d %H:%M:%f000', 'now'))"
            );
    }

    // A text of a schema goes to the database as it is written: only \" is an escape there.
    [Test]
    public async Task A_backslash_of_a_text_is_kept_and_a_line_break_is_written_as_itself()
    {
        const string schema =
            "module d; entity E { @primary id: Int; @default(\"a\\nb\") v: String; @default(\"c\nd\") w: String; }";

        var generated = Filled.Generated(schema, string.Empty);

        await Assert.That(generated).Contains("DEFAULT 'a\\nb'");

        // The statement is a raw string literal, so the second line is indented with the rest of it.
        await Assert.That(generated).Matches("DEFAULT 'c\n *d'");
        await Assert.That(Filled.CompileErrors(schema, string.Empty)).IsEmpty();
    }

    // A document is written as a text, in 'JsonText' as in 'Json'.
    [Test]
    [Arguments("@default(123) x: Json;")]
    [Arguments("@default(123) x: JsonText;")]
    [Arguments("@default(true) x: JsonText;")]
    [Arguments("@default(null) x: JsonText;")]
    public async Task A_document_takes_only_a_text_in_quotes(string member)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ @primary id: Int; {member} }}"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM058 ");
    }

    [Test]
    [Arguments("@default(\"123\") x: JsonText;")]
    [Arguments("@default(\"null\") x: JsonText;")]
    public async Task A_document_in_quotes_is_a_default(string member)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ @primary id: Int; {member} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }
}
