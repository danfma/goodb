using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>Set</c> is an <c>IReadOnlySet</c> over the key of its elements (034).</summary>
public sealed class SetCollectionTests
{
    private const string Others = """
        entity Note {
          id: Long @primary;
          owner: Owner;
          code: String;
          position: Int;
          optional_code: String?;
          data: Json;
        }
        """;

    [Test]
    public async Task A_set_is_a_read_only_set_that_compares_the_key_of_its_elements()
    {
        var schema = Schema("notes: Set<Note>;");
        var generated = Filled.Generated(schema, Read("id, code"));

        await Assert.That(Filled.Diagnostics(schema, Read("id, code"))).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Read("id, code"))).IsEmpty();
        await Assert
            .That(generated)
            .Contains("global::System.Collections.Generic.IReadOnlySet<ReadResultNotes> Notes");
        await Assert.That(generated).Contains("x.Id.Equals(y.Id)");
        await Assert.That(generated).DoesNotContain("x.Code.Equals(y.Code)");
    }

    [Test]
    [Arguments("List<Note>(order: id)")]
    [Arguments("Bag<Note>")]
    public async Task A_list_and_a_bag_are_lists(string type)
    {
        var generated = Filled.Generated(Schema($"notes: {type};"), Read("code"));

        await Assert
            .That(generated)
            .Contains("global::System.Collections.Generic.IReadOnlyList<ReadResultNotes> Notes");
        await Assert.That(generated).DoesNotContain("KeyedSet");
    }

    [Test]
    public async Task A_shape_that_leaves_out_the_key_says_both_ways_out()
    {
        var diagnostics = Filled.Diagnostics(Schema("notes: Set<Note>;"), Read("code"));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM303 ");
        await Assert.That(diagnostics[0]).Contains("'id'");
        await Assert.That(diagnostics[0]).Contains("select it");
        await Assert.That(diagnostics[0]).Contains("Bag");
    }

    [Test]
    public async Task The_key_named_is_the_one_that_compares()
    {
        var schema = Schema("notes: Set<Note>(key: code);", "unique(owner, code);");
        var generated = Filled.Generated(schema, Read("code"));

        await Assert.That(Filled.Diagnostics(schema, Read("code"))).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Read("code"))).IsEmpty();
        await Assert.That(generated).Contains("x.Code.Equals(y.Code)");

        var refused = Filled.Diagnostics(schema, Read("id"));

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).StartsWith("ORM303 ");
        await Assert.That(refused[0]).Contains("'code'");
    }

    [Test]
    public async Task A_key_that_names_the_primary_key_changes_nothing()
    {
        var plain = Filled.Generated(Schema("notes: Set<Note>;"), Read("id"));
        var named = Filled.Generated(Schema("notes: Set<Note>(key: id);"), Read("id"));

        await Assert
            .That(named[..named.IndexOf("SchemaSnapshotRegistry", System.StringComparison.Ordinal)])
            .IsEqualTo(
                plain[..plain.IndexOf("SchemaSnapshotRegistry", System.StringComparison.Ordinal)]
            );
    }

    [Test]
    [Arguments("missing", "ORM178 ", "no member 'missing'")]
    [Arguments("owner", "ORM178 ", "is a reference")]
    [Arguments("optional_code", "ORM178 ", "optional")]
    [Arguments("data", "ORM180 ", "Json")]
    [Arguments("position", "ORM179 ", "unique(owner, position);")]
    public async Task A_member_that_cannot_be_the_key_is_refused(
        string key,
        string number,
        string says
    )
    {
        var diagnostics = Filled.Diagnostics(
            Schema($"notes: Set<Note>(key: {key});"),
            Read("id, position")
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(number);
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    public async Task An_element_without_a_key_cannot_be_in_a_set()
    {
        var diagnostics = Filled.Diagnostics(
            """
            module app;
            entity Owner { id: Long @primary; notes: Set<Note>; }
            entity Note { owner: Owner; code: String; }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM302 ");
        await Assert.That(diagnostics[0]).Contains("key:");
        await Assert.That(diagnostics[0]).Contains("Bag");
    }

    [Test]
    public async Task A_key_of_several_members_is_compared_whole_through_its_references()
    {
        const string Schema = """
            module app;
            entity Owner { id: Long @primary; lines: Set<Line>; }
            entity Line { owner: Owner; number: Int; text: String; rules { primary(owner, number); } }
            """;

        const string Whole =
            "query read() { from o in Owner select o { lines: { owner: { id }, number } } }";

        await Assert.That(Filled.Diagnostics(Schema, Whole)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Whole)).IsEmpty();

        var generated = Filled.Generated(Schema, Whole);

        await Assert.That(generated).Contains("x.Owner.Id.Equals(y.Owner.Id)");
        await Assert.That(generated).Contains("x.Number.Equals(y.Number)");

        var refused = Filled.Diagnostics(
            Schema,
            "query read() { from o in Owner select o { lines: { number } } }"
        );

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).Contains("'owner: { id }'");
    }

    [Test]
    public async Task A_key_through_a_target_without_a_key_is_an_error_of_the_schema()
    {
        const string Schema = """
            module app;
            entity Owner { id: Long @primary; lines: Set<Line>; }
            entity Line { owner: Owner; part: Part; number: Int; rules { primary(owner, part); } }
            entity Part { a: Int; }
            """;

        var diagnostics = Filled.Diagnostics(
            Schema,
            "query read() { from o in Owner select o { lines: { number } } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert
            .That(diagnostics)
            .DoesNotContain(x => x.StartsWith("CS", System.StringComparison.Ordinal));
        await Assert
            .That(diagnostics)
            .Contains(x => x.StartsWith("ORM16", System.StringComparison.Ordinal));
    }

    [Test]
    public async Task A_key_through_a_target_with_a_composite_key_compares_every_part()
    {
        const string Schema = """
            module app;
            entity Owner { id: Long @primary; lines: Set<Line>; }
            entity Line { owner: Owner; part: Part; number: Int; rules { primary(owner, part); } }
            entity Part { a: Int; b: Int; rules { primary(a, b); } }
            """;

        const string Whole =
            "query read() { from o in Owner select o { lines: { owner: { id }, part: { a, b }, number } } }";

        await Assert.That(Filled.Diagnostics(Schema, Whole)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Whole)).IsEmpty();

        var generated = Filled.Generated(Schema, Whole);

        await Assert.That(generated).Contains("x.Part.A.Equals(y.Part.A)");
        await Assert.That(generated).Contains("x.Part.B.Equals(y.Part.B)");
    }

    [Test]
    public async Task A_refused_key_is_reported_once()
    {
        var diagnostics = Filled.Diagnostics(
            Schema("notes: Set<Note>(key: \"code\");"),
            Read("code")
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM300 ");
    }

    private static string Schema(string member, string rules = "") =>
        $"module app;\nentity Owner {{ id: Long @primary; {member} }}\n"
        + (
            string.IsNullOrEmpty(rules)
                ? Others
                : Others.Replace("  data: Json;\n}", $"  data: Json;\n  rules {{ {rules} }}\n}}")
        );

    private static string Read(string members) =>
        $"query read() {{ from o in Owner select o {{ notes: {{ {members} }} }} }}";
}
