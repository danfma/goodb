using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>047: what cannot be read of one item of a map, and what <c>from:</c> cannot say, is a build error.</summary>
public sealed class MapItemDiagnosticsTests
{
    private const string Schema = """
        module app;
        scalar Code extending String @max_length(3);
        entity Product {
          id: Long @primary;
          name: String;
          at: DateTime;
          tags: Set<String>;
          rows: List<String>;
          marks: Bag<Long>;
          labels: Map<String, String>;
          numbers: Map<Int, String>;
          titles: Map<String, Title>(key: locale);
          lines: List<Line>(order: [id]);
          notes: Set<Line>(owner: noted);
          locales: Set<String>(from: Title, value: locale);
          names: Map<String, String>(from: Title, key: locale, value: text);
          chosen: List<String>(from: Title, value: text, order: [id]);
        }
        entity Title { id: Long @primary; product: Product; locale: String; text: String; size: Int; note: String?; pinned: DateTime; rules { unique(product, locale); } }
        entity Line { id: Long @primary; product: Product; noted: Product; text: String; }
        """;

    [Test]
    [Arguments("p.rows[0]", "ORM405", "'list[n]' does not exist")]
    [Arguments("p.lines[0]", "ORM405", "'list[n]' does not exist")]
    [Arguments("p.tags[\"a\"]", "ORM405", "has no keys")]
    [Arguments("p.marks[1]", "ORM405", "has no keys")]
    [Arguments("p.notes[1]", "ORM405", "has no keys")]
    [Arguments("p.locales[\"a\"]", "ORM405", "has no keys")]
    [Arguments("p.name[\"a\"]", "ORM405", "only a Map")]
    [Arguments("p.titles[\"en\"].text", "ORM405", "'?.text'")]
    [Arguments("p.titles[\"en\"]?.missing", "ORM011", "missing")]
    [Arguments("p.numbers[\"a\"]", "ORM", "is not a value of type Int")]
    [Arguments("p.titles[1]?.text", "ORM", "is not a value of type String")]
    [Arguments("p.numbers[p.name]", "ORM", "cannot be compared with")]
    [Arguments("p.titles[p.id]?.text", "ORM", "cannot be compared with")]
    [Arguments("p.labels[\"a\"]?.Length", "ORM142", "")]
    [Arguments("p.titles[\"en\"]?.text[\"a\"]", "ORM405", "")]
    public async Task An_item_that_cannot_be_read_is_refused(string value, string id, string said)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q() {{ from p in Product select {{ x = {value} }} }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(id);
        await Assert.That(diagnostics[0]).Contains(said);
    }

    [Test]
    [Arguments("from p in Product where p.titles[\"en\"] == p.id select p", "ORM405")]
    [Arguments("from p in Product where p.titles[\"en\"] select p", "ORM405")]
    [Arguments("from p in Product order by p.titles[\"en\"] select p", "ORM405")]
    [Arguments("from p in Product select p { id, names: { x } }", "ORM409")]
    [Arguments("from p in Product select p { id, locales: x }", "ORM409")]
    [Arguments("from p in Product select p { id, all = (from n in p.locales select n) }", "ORM143")]
    public async Task A_form_that_does_not_exist_is_refused(string query, string id)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {query} }}");

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(id);
    }

    [Test]
    [Arguments("update Product p where p.id == id set { p.locales = tags }")]
    [Arguments("update Product p where p.id == id set { p.locales += \"a\" }")]
    [Arguments("update Product p where p.id == id set { p.locales -= \"a\" }")]
    [Arguments("update Product p where p.id == id set { p.names[\"a\"] = \"b\" }")]
    [Arguments("update Product p where p.id == id set { p.names -= \"a\" }")]
    [Arguments("insert Product p { p.id = id p.locales = tags }")]
    public async Task A_write_to_values_of_an_entity_names_the_entity(string statement)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"mutation m(id: Long, tags: Set<String>) {{ {statement} }}"
        );

        await Assert.That(diagnostics.Count).IsGreaterThan(0);
        await Assert.That(diagnostics[0]).StartsWith("ORM408");
        await Assert.That(diagnostics[0]).Contains("'Title'");
    }

    [Test]
    [Arguments("Set<String>(from: Title)", "ORM406")]
    [Arguments("Set<String>(value: locale)", "ORM406")]
    [Arguments("Set<String>(from: Title, value: locale, key: locale)", "ORM406")]
    [Arguments("Map<String, String>(from: Title, value: text)", "ORM177")]
    [Arguments("Map<String, Title>(key: locale, value: text)", "ORM406")]
    [Arguments("Set<String>(from: Missing, value: locale)", "ORM")]
    [Arguments("Set<String>(from: \"Title\", value: locale)", "ORM406")]
    [Arguments("Set<String>(from: Title, value: absent)", "ORM407")]
    [Arguments("Set<String>(from: Title, value: product)", "ORM407")]
    [Arguments("Set<String>(from: Title, value: note)", "ORM407")]
    [Arguments("Set<String>(from: Title, value: size)", "ORM407")]
    [Arguments("Set<Float>(from: Title, value: size)", "ORM330")]
    [Arguments("Set<Code>(from: Title, value: locale)", "ORM331")]
    [Arguments("List<String>(from: Title, value: text)", "ORM175")]
    [Arguments("Set<String>(from: Line, value: text)", "ORM039")]
    [Arguments("Map<String, String>(from: Line, key: text, value: text, owner: product)", "ORM179")]
    [Arguments("Map<Int, String>(from: Title, key: locale, value: text)", "ORM178")]
    public async Task A_declaration_of_values_of_an_entity_that_cannot_be_is_refused(
        string type,
        string id
    )
    {
        var diagnostics = Filled.Diagnostics(
            Schema.Replace(
                "locales: Set<String>(from: Title, value: locale);",
                $"locales: {type};"
            ),
            "query q() { from p in Product select p { id, locales } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(id);
    }

    [Test]
    [Arguments("from p in Product where p.names.ContainsKey(\"a\") select p")]
    [Arguments("from p in Product where p.names[\"a\"] == \"b\" select p")]
    [Arguments("from p in Product where count(p.names) > 0 select p")]
    [Arguments("from p in Product where any(from x in p.names where x == \"a\") select p")]
    [Arguments("from p in Product select p { id, names }")]
    public async Task A_read_of_a_map_of_values_without_a_key_says_so_and_does_not_crash(
        string query
    )
    {
        var diagnostics = Filled.Diagnostics(
            Schema.Replace(
                "names: Map<String, String>(from: Title, key: locale, value: text);",
                "names: Map<String, String>(from: Title, value: text);"
            ),
            $"query q() {{ {query} }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).Contains("'key: member' beside 'from:'");
        await Assert
            .That(diagnostics.Where(x => !x.StartsWith("ORM177", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task The_statements_compile()
    {
        const string Units = """
            query q(locale: String, key: Int) {
              from p in Product
              let t = p.titles[locale]
              where p.numbers[key] == "x" || t?.text == locale
              select p {
                id,
                locales,
                names,
                chosen,
                title = t { text },
                whole = t,
                two = p.titles[locale]?.text ?? p.titles["en"]?.text
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();

        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task Several_reads_of_one_item_are_one_join()
    {
        const string Units = """
            query q(locale: String) {
              from p in Product
              where p.titles[locale]?.text == "x"
              order by p.titles[locale]?.text
              select { a = p.titles[locale]?.text, b = p.titles[locale]?.size, c = p.titles["en"]?.text }
            }
            """;

        var generated = Filled.Generated(Schema, Units);

        await Assert.That(generated.Split("LEFT JOIN \"app\".\"title\"").Length - 1).IsEqualTo(2);
    }
}
