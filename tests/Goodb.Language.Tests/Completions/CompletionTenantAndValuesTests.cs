using Goodb.SourceGeneration.Parsing.Annotations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over session values and policies (041), column types (044), types of the user (045), one item of
// a map and values read from an entity (047), and Bytes (054).
public sealed class CompletionTenantAndValuesTests
{
    private const string Tenant = """
        module shop;

        session tenant_id: Uuid;

        scalar Sku extending String @csharp("App.Sku");

        """;

    private const string Catalogue = """
        module shop;

        entity Label {
            id: Int @primary;
            locale: String;
            text: String;
            rank: Int;
            note: String?;
            product: Product;
        }

        entity Product {
            id: Int @primary;
            names: Map<String, Label>(key: locale);

        """;

    // What the catalogue of annotations holds is offered somewhere, under the prefix that it has to be written with.
    [Test]
    public async Task Every_annotation_of_the_catalogue_is_offered_somewhere()
    {
        string[] places =
        [
            "module shop @|;",
            "module shop;\nsession tenant_id: Uuid @|;",
            "module shop;\nscalar Sku extending String @|;",
            "module shop;\n@|\nentity Product { id: Int @primary; }",
            "module shop;\nentity Product { id: Int @|; }",
        ];

        var offered = places.SelectMany(x => Asked.Labels(x)).ToHashSet();

        var missing = AnnotationCatalog
            .Definitions.Select(x =>
                x.RequiresDatabase ? $"{x.Databases[0].Value}::{x.Name}" : x.Name
            )
            .Where(x => !offered.Contains(x))
            .ToList();

        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task A_policy_is_offered_with_and_without_its_database()
    {
        var bare = Asked.Labels("module shop;\n@|\nentity Product { id: Int @primary; }");
        var prefixed = Asked.Labels(
            "module shop;\n@postgres::|\nentity Product { id: Int @primary; }"
        );
        var sqlite = Asked.Labels("module shop;\n@sqlite::|\nentity Product { id: Int @primary; }");

        await Assert.That(bare).Contains("policy").And.Contains("postgres::policy");
        await Assert.That(prefixed).IsEquivalentTo(["policy"]);
        await Assert.That(sqlite).IsEmpty();
    }

    [Test]
    public async Task A_column_type_is_offered_with_its_database_alone()
    {
        var bare = Asked.Labels("module shop;\nentity Product { id: Int @|; }");
        var prefixed = Asked.Labels("module shop;\nentity Product { id: Int @postgres::|; }");

        await Assert.That(bare).Contains("postgres::column_type").And.DoesNotContain("column_type");
        await Assert.That(prefixed).IsEquivalentTo(["column_type"]);
    }

    [Test]
    public async Task A_session_value_is_offered_in_a_unit_a_policy_and_a_default()
    {
        var inUnit = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid; }\n"
                + "query q() { from p in Product where p.tenant == | select p }"
        );
        var inPolicy = Asked.Labels(
            Tenant + "@policy(tenant == |)\nentity Product { id: Int @primary; tenant: Uuid; }"
        );
        var inDefault = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @default(|); }"
        );

        await Assert.That(inUnit).Contains("session::tenant_id");
        await Assert.That(inPolicy).Contains("session::tenant_id").And.Contains("tenant");
        await Assert.That(inDefault).Contains("session::tenant_id").And.Contains("std::now");
    }

    // '@check' reads no value of the session (041).
    [Test]
    public async Task No_session_value_is_offered_in_a_check()
    {
        var whole = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @check(tenant == |); }"
        );
        var prefixed = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid @check(tenant == session::|); }"
        );

        await Assert.That(whole).DoesNotContain("session::tenant_id");
        await Assert.That(prefixed).DoesNotContain("tenant_id");
    }

    [Test]
    public async Task After_the_word_session_nothing_but_the_name_of_a_value_is_offered()
    {
        var inUnit = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid; }\n"
                + "query q() { from p in Product where p.tenant == session::| select p }"
        );
        var inPolicy = Asked.Labels(
            Tenant
                + "@policy(tenant == session::ten|)\nentity Product { id: Int @primary; tenant: Uuid; }"
        );
        var inDefault = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @default(session::|); }"
        );
        var ofAnotherFile = Asked.Labels(
            "module shop;\nentity Product { id: Int @primary; tenant: Uuid @default(session::|); }",
            "module shop;\nsession tenant_id: Uuid;"
        );

        await Assert.That(inUnit).IsEquivalentTo(["tenant_id"]);
        await Assert.That(inPolicy).IsEquivalentTo(["tenant_id"]);
        await Assert.That(inDefault).IsEquivalentTo(["tenant_id"]);
        await Assert.That(ofAnotherFile).IsEquivalentTo(["tenant_id"]);
    }

    [Test]
    public async Task A_session_value_takes_the_types_that_it_can_hold()
    {
        var labels = Asked.Labels(
            "module shop;\nscalar Code extending String;\nscalar Doc extending Json;\nsession tenant_id: |"
        );

        await Assert.That(labels).Contains("Uuid").And.Contains("Code");
        await Assert
            .That(labels)
            .DoesNotContain("Json")
            .And.DoesNotContain("Bytes")
            .And.DoesNotContain("Doc");
    }

    // A scalar that names a C# type types a parameter and the values of a list, but no other collection (045).
    [Test]
    public async Task A_scalar_of_a_csharp_type_is_offered_for_a_parameter()
    {
        var whole = Asked.Labels(Tenant + "scalar Plain extending String;\nquery q(sku: |) { }");
        var ofList = Asked.Labels(Tenant + "query q(skus: List<|>) { }");
        var ofSet = Asked.Labels(Tenant + "query q(skus: Set<|>) { }");
        var ofMember = Asked.Labels(Tenant + "entity Product { skus: Set<|>; }");

        await Assert.That(whole).Contains("Sku").And.DoesNotContain("Plain");
        await Assert.That(ofList).Contains("Sku");
        await Assert.That(ofSet).DoesNotContain("Sku");
        await Assert.That(ofMember).DoesNotContain("Sku");
    }

    [Test]
    public async Task A_scalar_with_a_column_type_is_not_offered_for_the_values_of_a_collection()
    {
        var labels = Asked.Labels(
            "module shop;\nscalar Short36 extending String @postgres::column_type(\"varchar(36)\");\n"
                + "entity Product { codes: Set<|>; }"
        );

        await Assert.That(labels).Contains("String").And.DoesNotContain("Short36");
    }

    [Test]
    public async Task A_collection_of_values_is_offered_what_reads_it_from_an_entity()
    {
        var empty = Asked.Labels(Catalogue + "locales: Set<String>(|); }");
        var read = Asked.Labels(Catalogue + "locales: Set<String>(from: Label, |); }");
        var list = Asked.Labels(Catalogue + "locales: List<String>(from: Label, |); }");
        var entities = Asked.Labels(Catalogue + "labels: Set<Label>(|); }");

        await Assert.That(empty).IsEquivalentTo(["from", "value"]);
        await Assert.That(read).Contains("value").And.Contains("owner").And.DoesNotContain("key");
        await Assert.That(list).Contains("order").And.Contains("index");
        await Assert.That(entities).DoesNotContain("from").And.DoesNotContain("value");
    }

    [Test]
    public async Task What_from_value_and_key_name_is_offered()
    {
        var source = Asked.Labels(Catalogue + "locales: Set<String>(from: |); }");
        var value = Asked.Labels(Catalogue + "locales: Set<String>(from: Label, value: |); }");
        var key = Asked.Labels(Catalogue + "texts: Map<Int, String>(from: Label, key: |); }");

        await Assert.That(source).Contains("Label");
        await Assert.That(value).IsEquivalentTo(["locale", "text"]);
        await Assert.That(key).IsEquivalentTo(["id", "rank"]);
    }

    [Test]
    public async Task The_members_of_an_item_of_a_map_are_offered()
    {
        const string Unit = """

            }

            query q(locale: String) {
                from p in Product
            """;

        var inShape = Asked.Labels(Catalogue + Unit + " select { name = p.names[locale] { | } } }");
        var ofLet = Asked.Labels(
            Catalogue + Unit + " let name = p.names[locale] select { name = name { text, | } } }"
        );
        var afterDot = Asked.Labels(Catalogue + Unit + " select { x = p.names[locale]?.| } }");

        await Assert.That(inShape).Contains("text").And.Contains("locale");
        await Assert.That(ofLet).Contains("locale").And.DoesNotContain("text");
        await Assert.That(afterDot).Contains("text");
    }

    [Test]
    public async Task A_collection_of_values_read_from_an_entity_is_offered_what_it_takes()
    {
        const string Holders = """

                locales: Set<String>(from: Label, value: locale);
                texts: Map<String, String>(from: Label, key: locale, value: text);
            }

            """;

        var ofSet = InQuery(Holders, "select { x = p.locales.| }");
        var ofMap = InQuery(Holders, "select { x = p.texts.| }");
        var ofElement = InQuery(Holders, "select { x = p.locales.Any(v => v.|) }");
        var inShape = InQuery(Holders, "select p { | }");

        await Assert
            .That(ofSet)
            .Contains("Contains")
            .And.Contains("Any")
            .And.DoesNotContain("text");
        await Assert.That(ofMap).Contains("ContainsKey").And.DoesNotContain("Contains");
        await Assert.That(ofElement).Contains("StartsWith");
        await Assert.That(inShape).Contains("locales").And.Contains("texts");
        await Assert.That(inShape).DoesNotContain("locales: { id }");
    }

    [Test]
    public async Task A_bytes_is_offered_its_length()
    {
        var labels = Asked.Labels(
            "module shop;\nentity File { id: Int @primary; content: Bytes; }\n"
                + "query q() { from f in File select { size = f.content.| } }"
        );

        await Assert.That(labels).IsEquivalentTo(["Length"]);
    }

    [Test]
    public async Task A_query_that_reads_no_table_is_offered_functions_where_there_are_session_values()
    {
        const string Body =
            "function same(v: Uuid): Uuid = postgres::same($v);\nquery q() { select { x = | } }";

        var with = Asked.Labels(Tenant + Body);
        var without = Asked.Labels("module shop;\n" + Body);

        await Assert.That(with).Contains("same").And.Contains("session::tenant_id");
        await Assert.That(without).IsEmpty();
    }

    private static IReadOnlyList<string> InQuery(string holders, string select) =>
        Asked.Labels(Catalogue + holders + "query q() { from p in Product " + select + " }");
}
