using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A collection of values is a column of its owner (037).</summary>
public sealed class ValueCollectionDeclarationTests
{
    private const string Accepted =
        "String, Char, Byte, Short, Int, Long, Decimal, Bool, Uuid, DateTime, LocalDateTime, Date, Time";

    [Test]
    [Arguments("Set<String>")]
    [Arguments("List<Char>")]
    [Arguments("Bag<Byte>")]
    [Arguments("Set<Short>")]
    [Arguments("List<Int>")]
    [Arguments("Bag<Long>")]
    [Arguments("Set<Decimal>")]
    [Arguments("List<Bool>")]
    [Arguments("Bag<Uuid>")]
    [Arguments("Set<DateTime>")]
    [Arguments("List<LocalDateTime>")]
    [Arguments("Bag<Date>")]
    [Arguments("Set<Time>")]
    [Arguments("Map<String, String>")]
    [Arguments("Map<Uuid, Decimal>")]
    [Arguments("Map<Long, Bool>")]
    public async Task An_accepted_type_declares_and_compiles(string type)
    {
        var schema = Schema($"values: {type};");

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, string.Empty)).IsEmpty();
    }

    [Test]
    public async Task A_scalar_without_constraints_and_an_alias_count_as_what_they_stand_for()
    {
        const string Schema = """
            module app;
            scalar Email extending String;
            alias Code = Int;
            alias Tags = Set<Email>;
            entity Product {
              id: Long @primary;
              emails: List<Email>;
              codes: Map<Code, Email>;
              tags: Tags;
            }
            """;

        var generated = Filled.Generated(Schema, string.Empty);

        await Assert.That(Filled.Diagnostics(Schema)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, string.Empty)).IsEmpty();
        await Assert
            .That(generated)
            .Contains("IReadOnlyDictionary<int, string> Codes")
            .And.Contains("IReadOnlySet<string> Tags")
            .And.Contains("IReadOnlyList<string> Emails");
    }

    [Test]
    public async Task The_column_is_not_null_with_the_empty_collection_as_its_default()
    {
        var generated = Filled.Generated(
            Schema(
                """tags: Set<String>; images: List<Long> @column("image_urls"); titles: Map<String, String>;"""
            ),
            string.Empty
        );

        await Assert
            .That(generated)
            .Contains("\"tags\" text[] NOT NULL DEFAULT '{}'")
            .And.Contains("\"image_urls\" bigint[] NOT NULL DEFAULT '{}'")
            .And.Contains("\"titles\" jsonb NOT NULL DEFAULT '{}'")
            .And.Contains("\"tags\" TEXT NOT NULL DEFAULT '[]'")
            .And.Contains("\"titles\" TEXT NOT NULL DEFAULT '{}'")
            .And.Contains("new(\"tags\", \"Set<String>\", true, false, \"'{}'\")")
            .And.Contains("new(\"titles\", \"Map<String, String>\", true, false, \"'{}'\")");
    }

    // A text that is written the same way is the text on both databases.
    [Test]
    public async Task A_text_that_reads_as_an_empty_collection_keeps_its_default()
    {
        var generated = Filled.Generated(
            Schema("""braces: String @default("{}");"""),
            string.Empty
        );

        await Assert
            .That(generated)
            .Contains("\"braces\" TEXT NOT NULL DEFAULT '{}'")
            .And.DoesNotContain("DEFAULT '[]'");
    }

    [Test]
    [Arguments("Set<Float>", "Float")]
    [Arguments("List<Double>", "Double")]
    [Arguments("Bag<Json>", "Json")]
    [Arguments("Set<JsonText>", "JsonText")]
    [Arguments("Map<String, Double>", "Double")]
    [Arguments("Map<Double, String>", "Double")]
    [Arguments("Map<Decimal, String>", "Decimal")]
    public async Task A_type_that_a_collection_cannot_hold_lists_those_it_can(
        string type,
        string refused
    )
    {
        var diagnostics = Of($"values: {type};");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM330 ");
        await Assert.That(diagnostics[0]).Contains(refused);
        await Assert
            .That(diagnostics[0])
            .Contains(
                type.StartsWith("Map<D", StringComparison.Ordinal) ? "Int, Long, Bool" : Accepted
            );
    }

    [Test]
    [Arguments("values: Set<Code>;")]
    [Arguments("values: Map<Code, String>;")]
    [Arguments("values: Map<String, Code>;")]
    [Arguments("values: Codes;")]
    public async Task A_scalar_with_constraints_is_refused_and_says_why(string member)
    {
        var diagnostics = Filled.Diagnostics(
            "module app;\nscalar Code extending String @max_length(3);\n"
                + "alias Codes = Map<Code, String>;\n"
                + $"entity Product {{ id: Long @primary; {member} }}"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM331 ");
        await Assert.That(diagnostics[0]).Contains("Code");
        await Assert.That(diagnostics[0]).Contains("neither database checks the items of a column");
    }

    [Test]
    [Arguments("@max_length(3)")]
    [Arguments("@check(values != values)")]
    [Arguments("@primary")]
    [Arguments("@unique")]
    [Arguments("@concurrency")]
    [Arguments("@generated")]
    [Arguments("@default(\"a\")")]
    public async Task An_annotation_of_one_value_is_refused(string annotation)
    {
        var diagnostics = Of($"values: Set<String> {annotation};");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM332 ");
        await Assert.That(diagnostics[0]).Contains("values");
    }

    [Test]
    [Arguments("@unique(id, values)")]
    [Arguments("@primary(id, values)")]
    [Arguments("@check(values is not null)")]
    public async Task A_constraint_of_the_entity_cannot_name_it(string annotation)
    {
        var diagnostics = Filled.Diagnostics(
            $"module app;\n{annotation} entity Product {{ id: Long; values: List<String>; }}"
        );

        await Assert
            .That(diagnostics.Where(x => x.StartsWith("ORM332 ", StringComparison.Ordinal)))
            .Count()
            .IsEqualTo(1);
    }

    [Test]
    [Arguments("values: Set<String>?;")]
    [Arguments("values: List<String?>;")]
    [Arguments("values: Map<String?, String>;")]
    [Arguments("values: Map<String, String?>;")]
    public async Task An_optional_element_or_collection_is_an_error(string member)
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM333 ");
    }

    [Test]
    [Arguments("Set<String>(key: id)", "'key'")]
    [Arguments("List<String>(order: id)", "'order'")]
    [Arguments("List<String>(index: id)", "'index'")]
    [Arguments("Bag<String>(owner: id)", "'owner'")]
    [Arguments("Map<String, String>(key: id)", "'key'")]
    [Arguments("List<String>()", "no option")]
    public async Task An_option_says_nothing_about_values(string type, string says)
    {
        var diagnostics = Of($"values: {type};");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM300 ");
        await Assert.That(diagnostics[0]).Contains(says);
        await Assert.That(diagnostics[0]).Contains("takes no option");
    }

    [Test]
    [Arguments("values: Set<String>(table: \"x\");", "'table'")]
    [Arguments("values: Set<String>(from: id);", "'from'")]
    public async Task A_table_or_a_source_of_the_values_does_not_exist_yet(
        string member,
        string says
    )
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM140 ");
        await Assert.That(diagnostics[0]).Contains(says);
        await Assert.That(diagnostics[0]).Contains("does not exist yet");
    }

    [Test]
    public async Task A_struct_does_not_exist_yet()
    {
        var diagnostics = Filled.Diagnostics(
            "module app;\nstruct Address { street: String; }\nentity Product { id: Long @primary; }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM140 ");
        await Assert.That(diagnostics[0]).Contains("'struct' does not exist yet");
    }

    private static string[] Of(string member) => Filled.Diagnostics(Schema(member));

    private static string Schema(string member) =>
        $"module app;\nentity Product {{ id: Long @primary; {member} }}";
}
