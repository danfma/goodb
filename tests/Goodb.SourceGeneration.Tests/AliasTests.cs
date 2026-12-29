using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>035: <c>alias Name = Type;</c> is another name for a type, and is gone after the parser.</summary>
public sealed class AliasTests
{
    private const string Written = """
        module app;

        scalar Locale extending String @max_length(5);

        entity Title {
          id: Uuid @primary;
          page: Page;
          locale: Locale;
          text: String;
          price: Decimal;
          discount: Decimal?;
          siblings: Map<Locale, Title>(key: locale);

          rules {
            unique(page, locale);
          }
        }

        entity Page {
          id: Uuid @primary;
          ordered: List<Title>(order: text);
          titles: Set<Title>;
          by_locale: Map<Locale, Title>(key: locale);
        }

        query by_id(id: Uuid) { from t in Title where t.id == id select t }
        query by_ids(ids: List<Uuid>) { from t in Title where t.id in ids select t }
        query pages() { from p in Page select p { id, titles: { id, price } } }
        query priced(price: optional Decimal) { from t in Title where t.price == price when price select t }
        mutation add(id: Uuid, page: Uuid, locale: String, text: String, price: Decimal) {
          insert Title t { t.id = id t.page = page t.locale = locale t.text = text t.price = price }
        }
        mutation reprice(id: Uuid, price: Decimal) { update Title t where t.id == id set { t.price = price } }
        mutation drop(id: Uuid) { delete Title t where t.id == id }
        """;

    private const string Aliased = """
        module app;

        scalar Locale extending Text @max_length(5);

        entity Title {
          id: Key @primary;
          page: Sheet;
          locale: Language;
          text: Text;
          price: Money;
          discount: Money?;
          siblings: Siblings(key: locale);

          rules {
            unique(page, locale);
          }
        }

        entity Page {
          id: Key @primary;
          ordered: List<Entry>(order: text);
          titles: Titles;
          by_locale: Map<Language, Entry>(key: locale);
        }

        query by_id(id: Key) { from t in Entry where t.id == id select t }
        query by_ids(ids: Keys) { from t in Title where t.id in ids select t }
        query pages() { from p in Sheet select p { id, titles: { id, price } } }
        query priced(price: optional Money) { from t in Title where t.price == price when price select t }
        mutation add(id: Key, page: Key, locale: Text, text: Text, price: Money) {
          insert Entry t { t.id = id t.page = page t.locale = locale t.text = text t.price = price }
        }
        mutation reprice(id: Key, price: Money) { update Entry t where t.id == id set { t.price = price } }
        mutation drop(id: Key) { delete Entry t where t.id == id }

        alias Text = String;
        alias Key = Uuid;
        alias Money = Amount;
        alias Amount = Decimal;
        alias Language = Locale;
        alias Entry = Title;
        alias Sheet = Page;
        alias Titles = Set<Entry>;
        alias Siblings = Map<Language, Entry>;
        alias Keys = List<Key>;
        """;

    [Test]
    public async Task A_schema_with_aliases_generates_what_the_schema_of_their_types_does()
    {
        var written = GeneratedOutput.Run(Written);
        var aliased = GeneratedOutput.Run(Aliased);

        await Assert.That(written.Diagnostics).IsEmpty();
        await Assert.That(aliased.Diagnostics).IsEmpty();
        await Assert
            .That(GeneratedOutput.Sources(aliased))
            .IsEqualTo(GeneratedOutput.Sources(written));
    }

    [Test]
    [Arguments("from e in {0} join t in {1} on t.page == e.id select e")]
    [Arguments("from e in {0} where (from t in {1} where t.page == e.id select t).Any() select e")]
    public async Task An_alias_is_the_source_of_a_join_and_of_a_query_in_parentheses(string query)
    {
        const string Schema = """
            module app;
            entity Page { id: Uuid @primary; }
            entity Title { id: Uuid @primary; page: Uuid; }
            alias Sheet = Page;
            alias Entry = Title;
            """;

        var written = GeneratedOutput.Run(
            $"{Schema} query q() {{ {string.Format(System.Globalization.CultureInfo.InvariantCulture, query, "Page", "Title")} }}"
        );

        var aliased = GeneratedOutput.Run(
            $"{Schema} query q() {{ {string.Format(System.Globalization.CultureInfo.InvariantCulture, query, "Sheet", "Entry")} }}"
        );

        await Assert.That(written.Diagnostics).IsEmpty();
        await Assert.That(aliased.Diagnostics).IsEmpty();
        await Assert
            .That(GeneratedOutput.Sources(aliased))
            .IsEqualTo(GeneratedOutput.Sources(written));
    }

    [Test]
    [Arguments("from e in E join b in Broken on b.id == e.id select e")]
    [Arguments("from e in E where (from b in Broken select b).Any() select e")]
    public async Task A_broken_alias_as_such_a_source_says_nothing_more(string query)
    {
        var result = GeneratedOutput.Run(
            $"module app; entity E {{ id: Int @primary; }} alias Broken = Nothing; query q() {{ {query} }}"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM320"]);
    }

    [Test]
    public async Task An_alias_is_declared_in_any_file_of_the_module_and_used_before_it()
    {
        var split = GeneratedOutput.Run(
            ("schema/app.goql", "module app; entity A { id: Key @primary; }"),
            ("schema/types.goql", "module app; alias Key = Uuid;"),
            (
                "schema/units.goql",
                "module app; query q(id: Key) { from a in A where a.id == id select a }"
            )
        );
        var written = GeneratedOutput.Run(
            ("schema/app.goql", "module app; entity A { id: Uuid @primary; }"),
            ("schema/types.goql", "module app;"),
            (
                "schema/units.goql",
                "module app; query q(id: Uuid) { from a in A where a.id == id select a }"
            )
        );

        await Assert.That(split.Diagnostics).IsEmpty();
        await Assert
            .That(GeneratedOutput.Sources(split))
            .IsEqualTo(GeneratedOutput.Sources(written));
    }

    [Test]
    public async Task An_alias_of_another_module_is_reached()
    {
        var result = GeneratedOutput.Run(
            ("schema/types.goql", "module other; alias Key = Uuid;"),
            ("schema/app.goql", "module app; entity A { id: Key @primary; }")
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task An_alias_of_an_abstract_entity_can_be_extended()
    {
        var aliased = GeneratedOutput.Run(
            "module app; abstract entity Party { id: Uuid @primary; } alias P = Party; entity A extending P { }"
        );
        var written = GeneratedOutput.Run(
            "module app; abstract entity Party { id: Uuid @primary; } entity A extending Party { }"
        );

        await Assert.That(aliased.Diagnostics).IsEmpty();
        await Assert
            .That(GeneratedOutput.Sources(aliased))
            .IsEqualTo(GeneratedOutput.Sources(written));
    }

    [Test]
    [Arguments("alias A = String?;")]
    [Arguments("alias A = List<B?>;")]
    [Arguments("alias A = Map<String?, B>;")]
    public async Task An_alias_is_not_optional(string alias)
    {
        var result = GeneratedOutput.Run(
            $"module app; {alias} entity B {{ id: Int @primary; a: A?; }}"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM322"]);
    }

    [Test]
    public async Task An_alias_takes_no_annotation_and_the_message_names_the_scalar()
    {
        var result = GeneratedOutput.Run(
            "module app; @max_length(5) alias A = String; entity B { id: Int @primary; a: A; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM036"]);
        await Assert.That(GeneratedOutput.Messages(result)[0]).Contains("'scalar'");
    }

    [Test]
    [Arguments("alias A = A;", "A -> A")]
    [Arguments("alias A = B; alias B = C; alias C = A;", "A -> B -> C -> A")]
    [Arguments("alias A = List<A>;", "A -> A")]
    [Arguments("alias A = Map<A, B>;", "A -> A")]
    public async Task An_alias_of_itself_is_one_error_that_names_the_cycle(
        string aliases,
        string cycle
    )
    {
        var result = GeneratedOutput.Run(
            $$"""
            module app;
            {{aliases}}
            entity E { id: Int @primary; a: A; other: A?; }
            query q(a: A) { from e in E select e }
            """
        );

        await Assert
            .That(string.Join("|", GeneratedOutput.Messages(result)))
            .IsEqualTo($"Alias 'A' names itself: {cycle}");
    }

    [Test]
    public async Task A_cycle_over_two_files_is_reported_once()
    {
        var result = GeneratedOutput.Run(
            ("schema/a.goql", "module app; alias A = B;"),
            ("schema/b.goql", "module app; alias B = A; entity E { id: Int @primary; a: A; }")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM321"]);
    }

    [Test]
    [Arguments("alias A = Nothing;")]
    [Arguments("alias A = str;")]
    [Arguments("alias A = Set<Nothing>;")]
    [Arguments("alias A = Map<Nothing, B>;")]
    [Arguments("alias A = Nothing; alias C = A;")]
    public async Task An_alias_of_what_does_not_exist_is_reported_once_where_it_is(string aliases)
    {
        var result = GeneratedOutput.Run(
            $$"""
            module app;
            {{aliases}}
            entity B { id: Int @primary; a: A; other: A?; }
            query q(a: A) { from b in B select b }
            mutation m(a: A) { delete A x where x.id == 1 }
            """
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM320"]);
        await Assert
            .That(result.Diagnostics[0].Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(1);
        await Assert.That(result.Results.Single().Exception).IsNull();
    }

    [Test]
    [Arguments("alias B = String;")]
    [Arguments("alias Code = String;")]
    [Arguments("alias Shared = String;")]
    [Arguments("alias Template = String;")]
    [Arguments("alias Audited = String;")]
    [Arguments("alias String = Int;")]
    [Arguments("alias List = Int;")]
    [Arguments("alias Twice = Int; alias Twice = Long;")]
    public async Task A_name_that_something_has_is_refused(string alias)
    {
        var result = GeneratedOutput.Run(
            ("schema/other.goql", "module app; entity Shared { id: Int @primary; }"),
            (
                "schema/app.goql",
                $$"""
                module app;
                scalar Code extending String;
                abstract entity Template { x: Int; }
                trait Audited { y: Int; }
                entity B { id: Int @primary; name: String; }
                {{alias}}
                """
            )
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM323"]);
    }

    [Test]
    public async Task A_message_about_a_member_names_the_alias()
    {
        var result = GeneratedOutput.Run(
            "module app; alias Text = String; entity B { id: Int @primary; a: Text @min(1); }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM030"]);
        await Assert.That(GeneratedOutput.Messages(result)[0]).Contains("'Text'");
    }

    [Test]
    public async Task A_message_about_a_reference_names_the_alias()
    {
        var result = GeneratedOutput.Run(
            """
            module app;
            alias Pair = Two;
            entity Two { a: Int; b: Int; rules { primary(a, b); } }
            entity C { id: Int @primary; pair: Pair @column("x"); }
            """
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM341"]);
        await Assert.That(GeneratedOutput.Messages(result)[0]).Contains("'Pair'");
    }

    [Test]
    public async Task A_collection_of_a_collection_alias_is_refused()
    {
        var result = GeneratedOutput.Run(
            "module app; alias Many = Set<B>; entity B { id: Int @primary; b: B?; all: List<Many>; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM001");
    }

    [Test]
    public async Task A_collection_alias_takes_no_question_mark()
    {
        var result = GeneratedOutput.Run(
            "module app; alias Many = Set<B>; entity B { id: Int @primary; all: Many?; }"
        );

        await Assert.That(GeneratedOutput.Ids(result).Distinct()).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    public async Task The_words_stay_names_elsewhere()
    {
        var result = GeneratedOutput.Run(
            """
            module app;
            entity alias { id: Int @primary; trait: Int; alias: String; }
            query trait(alias: Int) { from trait in alias where trait.id == alias select trait }
            mutation alias(trait: Int) { delete alias alias where alias.trait == trait }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task An_edit_that_changes_no_name_of_the_module_reads_no_other_file_again()
    {
        var schema = new TestAdditionalText(
            "schema/app.goql",
            "module app; entity A { id: Key @primary; }"
        );
        var types = new TestAdditionalText("schema/types.goql", "module app; alias Key = Uuid;");
        var units = new TestAdditionalText("schema/units.goql", "module app;");
        var driver = GeneratorTestHarness.CreateDriver(schema, types, units);
        var compilation = CSharpCompilation.Create("Test");

        driver = driver.RunGenerators(compilation);
        driver = driver.ReplaceAdditionalText(
            units,
            new TestAdditionalText(
                "schema/units.goql",
                "module app; query q() { from a in A select a }"
            )
        );
        driver = driver.RunGenerators(compilation);

        var parsed = driver
            .GetRunResult()
            .Results[0]
            .TrackedSteps["ParseSchema"]
            .SelectMany(x => x.Outputs)
            .Select(x => x.Reason);

        await Assert.That(parsed.Count(x => x == IncrementalStepRunReason.Cached)).IsEqualTo(2);
    }

    [Test]
    public async Task An_alias_that_changes_is_followed_by_the_files_that_use_it()
    {
        var schema = new TestAdditionalText(
            "schema/app.goql",
            "module app; entity A { id: Key @primary; }"
        );
        var types = new TestAdditionalText("schema/types.goql", "module app; alias Key = Uuid;");
        var driver = GeneratorTestHarness.CreateDriver(schema, types);
        var compilation = CSharpCompilation.Create("Test");

        driver = driver.RunGenerators(compilation);
        driver = driver.ReplaceAdditionalText(
            types,
            new TestAdditionalText("schema/types.goql", "module app; alias Key = Long;")
        );
        driver = driver.RunGenerators(compilation);

        var entity = driver
            .GetRunResult()
            .Results[0]
            .GeneratedSources.Single(x => x.HintName.EndsWith("A.g.cs", StringComparison.Ordinal))
            .SourceText.ToString();

        await Assert.That(entity).Contains("long Id");
    }
}
