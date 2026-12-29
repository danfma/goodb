using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>order:</c> and <c>key:</c> (030, 034): what the build refuses, and what the statements say.</summary>
public sealed class CollectionOrderTests
{
    private const string Line = """
        entity Line {
          id: Long @primary;
          order: Order;
          position: Int;
          code: String;
          note: String?;
          done: Bool;
          data: Json;
          text: JsonText;
          other: Other;
        }

        entity Other { id: Long @primary; }
        """;

    private const string Query = "query read() { from o in Order select o { items: { code } } }";

    [Test]
    public async Task A_list_without_an_order_says_how_to_write_one()
    {
        var diagnostics = Of("items: List<Line>;");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM175 ");
        await Assert.That(diagnostics[0]).Contains("(order: id)");
        await Assert.That(diagnostics[0]).Contains("Set");
    }

    [Test]
    [Arguments("missing", "no member 'missing'")]
    [Arguments("order", "'order' is a reference")]
    [Arguments("done", "Bool")]
    [Arguments("data", "Json")]
    [Arguments("text", "JsonText")]
    [Arguments("[position, position desc]", "more than once")]
    public async Task A_member_that_cannot_order_is_refused(string order, string says)
    {
        var diagnostics = Of($"items: List<Line>(order: {order});");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM176 ");
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    public async Task A_list_of_an_element_without_a_key_is_refused()
    {
        var diagnostics = Filled.Diagnostics(
            """
            module app;
            entity Order { id: Long @primary; items: List<Line>(order: position); }
            entity Line { order: Order; position: Int; }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM181 ");
    }

    // The key ends the order, so a key that is itself refused leaves the list with none to read.
    [Test]
    [Arguments("entity Line { order: Order; position: Int; rules { primary(nope); } }")]
    [Arguments(
        "entity Line { order: Order; position: Int; gone: Gone; rules { primary(gone, position); } }"
    )]
    [Arguments(
        "entity Line { order: Order; position: Int; more: Set<Order>; rules { primary(more, position); } }"
    )]
    public async Task A_list_over_a_refused_key_does_not_stop_the_generator(string line)
    {
        var diagnostics = Filled.Diagnostics(
            $"module app;\nentity Order {{ id: Long @primary; items: List<Line>(order: position); }}\n{line}",
            "query read() { from o in Order select o { items: { position } } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert
            .That(diagnostics.Where(x => x.StartsWith("CS8785", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task A_map_without_a_key_is_refused()
    {
        var diagnostics = Of("items: Map<String, Line>;");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM177 ");
        await Assert.That(diagnostics[0]).Contains("(key: member)");
    }

    [Test]
    [Arguments("items: Map<String, Line>(key: missing);", "no member 'missing'")]
    [Arguments("items: Map<Long, Line>(key: order);", "is a reference")]
    [Arguments("items: Map<String, Line>(key: note);", "optional")]
    [Arguments("items: Map<String, Line>(key: position);", "Int")]
    public async Task A_member_that_cannot_be_the_key_is_refused(string member, string says)
    {
        var diagnostics = Of(member, unique: "unique(order, position);");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM178 ");
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    [Arguments("items: Map<Json, Line>(key: data);")]
    [Arguments("items: Map<JsonText, Line>(key: text);")]
    [Arguments("items: Map<Other, Line>(key: code);")]
    public async Task A_type_that_cannot_be_a_key_is_refused(string member)
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM180 ");
    }

    [Test]
    [Arguments("")]
    [Arguments("unique(order, position);")]
    [Arguments("unique(order, code, position);")]
    public async Task A_key_that_two_elements_can_share_shows_the_unique_to_add(string unique)
    {
        var diagnostics = Of("items: Map<String, Line>(key: code);", unique);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM179 ");
        await Assert.That(diagnostics[0]).Contains("unique(order, code);");
    }

    [Test]
    [Arguments("items: Map<String, Line>(key: code);", "unique(order, code);")]
    [Arguments("items: Map<String, Line>(key: code);", "unique(code, order);")]
    [Arguments("items: Map<String, Line>(key: code);", "@unique")]
    [Arguments("items: Map<Long, Line>(key: id);", "")]
    public async Task A_key_that_is_unique_in_its_owner_is_taken(string member, string unique)
    {
        await Assert.That(Of(member, unique)).IsEmpty();
    }

    [Test]
    public async Task A_scalar_counts_as_its_base_on_both_sides()
    {
        const string Schema = """
            module app;
            scalar Sku extending String;
            entity Order { id: Long @primary; items: Map<Sku, Line>(key: sku); more: Map<String, Line>(key: sku); }
            entity Line { order: Order; sku: Sku; rules { primary(order, sku); } }
            """;

        const string Units =
            "query read() { from o in Order select o { items: { sku }, more: { sku } } }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task An_inherited_collection_is_reported_once()
    {
        var diagnostics = Filled.Diagnostics(
            """
            module app;
            abstract entity Listed { items: List<Line>; }
            entity Order extending Listed { id: Long @primary; }
            entity Quote extending Listed { id: Long @primary; }
            entity Line { id: Long @primary; order: Order; }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Every_column_of_a_list_is_aggregated_in_one_order_ending_in_the_key()
    {
        var generated = Generated(
            "items: List<Line>(order: position desc);",
            "query read() { from o in Order select o { items: { code, note } } }"
        );

        await Assert
            .That(generated)
            .Contains(
                """array_agg("items"."code" ORDER BY "items"."position" DESC, "items"."id" ASC) AS c0"""
            );

        await Assert
            .That(generated)
            .Contains(
                """array_agg("items"."note" ORDER BY "items"."position" DESC, "items"."id" ASC) AS c1"""
            );

        await Assert
            .That(generated)
            .Contains(
                """json_group_array("items"."code" ORDER BY "items"."position" DESC, "items"."id" ASC)"""
            );

        await Assert.That(generated).DoesNotContain("string Position");
        await Assert.That(generated).DoesNotContain("int Position, ");
    }

    [Test]
    [Arguments("Set")]
    [Arguments("Bag")]
    public async Task A_set_and_a_bag_are_aggregated_in_no_order(string kind)
    {
        // A Set selects the key that compares its elements (034).
        var generated = Generated(
            $"items: {kind}<Line>;",
            "query read() { from o in Order select o { items: { code, id } } }"
        );

        await Assert.That(generated).Contains("""array_agg("items"."code") AS c0""");
        await Assert.That(generated).Contains("""json_group_array("items"."code")""");
    }

    [Test]
    public async Task A_map_is_a_dictionary_whose_elements_do_not_show_a_key_left_out()
    {
        var schema = Schema("items: Map<String, Line>(key: code);", "@unique(order, code)");
        const string Units = "query read() { from o in Order select o { items: { position } } }";
        var generated = Filled.Generated(schema, Units);

        await Assert
            .That(generated)
            .Contains(
                "global::System.Collections.Generic.IReadOnlyDictionary<string, ReadResultItems> Items"
            );

        await Assert
            .That(generated)
            .Contains("sealed partial record ReadResultItems(int Position);");
        await Assert.That(generated).DoesNotContain("array_agg(\"items\".\"code\" ORDER BY");
        await Assert.That(Filled.CompileErrors(schema, Units)).IsEmpty();
    }

    // The migrations have nothing to see in either option.
    [Test]
    public async Task The_snapshot_of_the_schema_does_not_change()
    {
        var plain = Snapshot(Schema("items: Set<Line>;", "unique(order, code);"));

        var annotated = Snapshot(
            Schema(
                "items: List<Line>(order: position); mapped: Map<String, Line>(key: code);",
                "unique(order, code);"
            )
        );

        await Assert.That(annotated).IsEqualTo(plain);
    }

    private static string Snapshot(string schema)
    {
        var generated = Filled.Generated(schema, string.Empty);
        var start = generated.IndexOf("SchemaSnapshotRegistry", StringComparison.Ordinal);

        // The text of the files, which the snapshot also carries, does differ.
        var end = generated.IndexOf("Sources = new", start, StringComparison.Ordinal);

        return generated[start..end];
    }

    private static string Schema(string member, string unique)
    {
        var line =
            unique == "@unique" ? Line.Replace("code: String;", "code: String @unique;")
            : string.IsNullOrEmpty(unique) ? Line
            : Line.Replace("  other: Other;\n}", $"  other: Other;\n  rules {{ {unique} }}\n}}");

        return $"module app;\nentity Order {{ id: Long @primary; {member} }}\n{line}";
    }

    // With a query that reads the collection, so that a refused declaration is seen not to break the generator.
    private static string[] Of(string member, string unique = "") =>
        Filled.Diagnostics(
            Schema(member, unique),
            member.Contains("items:", StringComparison.Ordinal) ? Query : string.Empty
        );

    private static string Generated(string member, string units) =>
        Filled.Generated(Schema(member, string.Empty), units);
}
