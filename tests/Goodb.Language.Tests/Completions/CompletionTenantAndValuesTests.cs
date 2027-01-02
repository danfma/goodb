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
        module shop

        session tenant_id: Uuid

        scalar Sku extending String @csharp("App.Sku")

        """;

    private const string Catalogue = """
        module shop

        entity Label {
            id: Int @primary
            locale: String
            text: String
            rank: Int
            note: String?
            product: Product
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
            "module shop\nsession tenant_id: Uuid @|;",
            "module shop\nscalar Sku extending String @|;",
            "module shop\n@|\nentity Product { id: Int @primary }",
            "module shop\nentity Product { id: Int @primary }\n@|\nview Cheap { from p in Product select { p.id } }",
            "module shop\n@|\nfunction tax(amount: Int): Int = \"tax\"",
            "module shop\nentity Product { id: Int @primary; rules { | } }",
            "module shop\nentity Product { id: Int @| }",
            "module shop\nentity Product { id: Int @primary }\nextension Product { next @| { this.id + 1 } }",
            "module shop\nentity Owner { id: Int @primary }\nentity Product { id: Int @primary; owner: Owner @| }",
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
        var bare = Asked.Labels("module shop\nentity Product { id: Int @primary; rules { | } }");
        var prefixed = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; rules { postgres::| } }"
        );
        var sqlite = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; rules { sqlite::| } }"
        );

        await Assert.That(bare).Contains("policy").And.Contains("postgres::policy");
        await Assert.That(prefixed).IsEquivalentTo(["policy", "check", "index", "no_overlap"]);
        await Assert.That(sqlite).IsEquivalentTo(["check"]);
    }

    [Test]
    public async Task A_column_type_is_offered_with_its_database_alone()
    {
        var bare = Asked.Labels("module shop\nentity Product { id: Int @| }");
        var prefixed = Asked.Labels("module shop\nentity Product { id: Int @postgres::| }");

        await Assert.That(bare).Contains("postgres::column_type").And.DoesNotContain("column_type");
        await Assert.That(prefixed).IsEquivalentTo(["column_type", "check", "index"]);
    }

    [Test]
    public async Task A_session_value_is_offered_in_a_unit_a_policy_and_a_default()
    {
        var inUnit = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid }\n"
                + "query q() { from p in Product where p.tenant == | select p }"
        );
        var inPolicy = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid; rules { policy(tenant == |) } }"
        );
        var inDefault = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @default(|) }"
        );

        var inDateTimeDefault = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; created: DateTime @default(|) }"
        );

        await Assert.That(inUnit).Contains("session.tenant_id");
        await Assert.That(inPolicy).Contains("session.tenant_id").And.Contains("tenant");
        await Assert.That(inDefault).Contains("session.tenant_id").And.DoesNotContain("now");

        await Assert
            .That(inDateTimeDefault)
            .Contains("now")
            .And.DoesNotContain("session.tenant_id");
    }

    // A time zone is a text (093), of whichever module its value is.
    [Test]
    public async Task Only_a_text_of_the_session_is_offered_as_a_time_zone()
    {
        var labels = Asked.Labels(
            Tenant
                + "session zone: String\nentity Visit { id: Int @primary; at: DateTime }\n"
                + "query q() { from v in Visit select { v.id; day = (v.at in zone |) } }",
            "module common\nsession shared_id: Uuid\nsession shared_zone: String"
        );

        await Assert
            .That(labels.Where(x => x.Contains("session.", StringComparison.Ordinal)))
            .IsEquivalentTo(["session.zone", "common.session.shared_zone"]);
    }

    // 099: a view takes no value of a session, of its module or of another.
    [Test]
    [Arguments("v.id == |", "where")]
    [Arguments("v.id == common.|", "where")]
    [Arguments("(v.at in zone |)", "day")]
    public async Task No_session_value_is_offered_in_a_view(string value, string place)
    {
        var body =
            place == "where"
                ? $"where {value} select {{ v.id }}"
                : $"select {{ v.id; day = {value} }}";

        var labels = Asked.Labels(
            "module shop\nsession zone: String\nentity Visit { id: Int @primary; at: DateTime }\n"
                + $"view Visited {{ from v in Visit {body} }}",
            "module common\nsession shared_zone: String\nsession shared_id: Int"
        );

        await Assert
            .That(labels.Where(x => x.Contains("session.", StringComparison.Ordinal)))
            .IsEmpty();
    }

    // '@check' reads no value of the session (041).
    [Test]
    public async Task No_session_value_is_offered_in_a_check()
    {
        var whole = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @check(tenant == |) }"
        );
        var prefixed = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @check(tenant == session.|) }"
        );

        await Assert.That(whole).DoesNotContain("session.tenant_id");
        await Assert.That(prefixed).DoesNotContain("tenant_id");
    }

    // 123: after the module and the word, the values of that module and not those of the one that is written.
    [Test]
    [Arguments("entity Product { id: Int @primary; tenant: Uuid @default(common.session.|) }")]
    [Arguments(
        "entity Product { id: Int @primary; tenant: Uuid; rules { policy(tenant == common.session.sha|) } }"
    )]
    [Arguments(
        "entity Product { id: Int @primary; tenant: Uuid }\nquery q() { from p in Product where p.tenant == common.session.| select p }"
    )]
    public async Task The_values_of_another_module_are_offered_after_its_name(string asked)
    {
        await Assert
            .That(Asked.Labels(Tenant + asked, "module common\nsession shared_id: Uuid"))
            .IsEquivalentTo(["shared_id"]);
    }

    // A member may have the name, and the row of a command comes before a module.
    [Test]
    [Arguments("mutation m() { delete Visit common where common.session.| }")]
    [Arguments(
        "mutation m() { update Visit common where common.id == 1 set { common.seen = common.session.| } }"
    )]
    public async Task After_a_member_named_session_its_members_are_offered(string asked)
    {
        var labels = Asked.Labels(
            Tenant
                + "entity Meeting { id: Int @primary; title: String }\n"
                + "entity Visit { id: Int @primary; seen: Int?; session: Meeting }\n"
                + asked,
            "module common\nsession shared_id: Uuid"
        );

        await Assert.That(labels).Contains("id").And.DoesNotContain("shared_id");
    }

    [Test]
    public async Task The_word_session_is_offered_after_a_module_that_has_values()
    {
        const string asked =
            "entity Product { id: Int @primary; tenant: Uuid; rules { policy(tenant == common.|) } }";

        var with = Asked.Labels(Tenant + asked, "module common\nsession shared_id: Uuid");
        var without = Asked.Labels(Tenant + asked, "module common\nscalar Code extending String");

        await Assert.That(with).Contains("session.shared_id");
        await Assert.That(without).DoesNotContain("session.shared_id");
    }

    // '@check' reads none of another module either.
    [Test]
    public async Task No_value_of_another_module_is_offered_in_a_check()
    {
        var labels = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid @check(tenant == common.session.|) }",
            "module common\nsession shared_id: Uuid"
        );

        await Assert.That(labels).DoesNotContain("shared_id");
    }

    [Test]
    public async Task After_the_word_session_nothing_but_the_name_of_a_value_is_offered()
    {
        var inUnit = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid }\n"
                + "query q() { from p in Product where p.tenant == session.| select p }"
        );
        var inPolicy = Asked.Labels(
            Tenant
                + "entity Product { id: Int @primary; tenant: Uuid; rules { policy(tenant == session.ten|) } }"
        );
        var inDefault = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @default(session.|) }"
        );
        var ofAnotherFile = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; tenant: Uuid @default(session.|) }",
            "module shop\nsession tenant_id: Uuid"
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
            "module shop\nscalar Code extending String\nscalar Doc extending Json\nsession tenant_id: |"
        );

        await Assert.That(labels).Contains("Uuid").And.Contains("Code");
        await Assert
            .That(labels)
            .DoesNotContain("Json")
            .And.DoesNotContain("Bytes")
            .And.DoesNotContain("Doc");
    }

    // A scalar, with a C# type or without one, types a parameter and the values of a list, but no other collection (045).
    [Test]
    public async Task A_scalar_is_offered_for_a_parameter_and_for_no_collection_of_it()
    {
        var whole = Asked.Labels(Tenant + "scalar Plain extending String\nquery q(sku: |) { }");
        var ofList = Asked.Labels(Tenant + "query q(skus: List<|>) { }");
        var ofSet = Asked.Labels(Tenant + "query q(skus: Set<|>) { }");
        var ofMember = Asked.Labels(Tenant + "entity Product { skus: Set<|> }");

        await Assert.That(whole).Contains("Sku").And.Contains("Plain");
        await Assert.That(ofList).Contains("Sku");
        await Assert.That(ofSet).DoesNotContain("Sku");
        await Assert.That(ofMember).DoesNotContain("Sku");
    }

    [Test]
    public async Task A_scalar_with_a_column_type_is_not_offered_for_the_values_of_a_collection()
    {
        var labels = Asked.Labels(
            "module shop\nscalar Short36 extending String @postgres::column_type(\"varchar(36)\")\n"
                + "entity Product { codes: Set<|> }"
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

        await Assert.That(empty).IsEquivalentTo(["from", "value", "table"]);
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
            Catalogue + Unit + " let name = p.names[locale]; select { name = name { text; | } } }"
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
        var ofElement = InQuery(Holders, "select { x = any(from v in p.locales where trim(|)) }");
        var inShape = InQuery(Holders, "select p { | }");

        await Assert
            .That(ofSet)
            .DoesNotContain("Contains")
            .And.DoesNotContain("Any")
            .And.DoesNotContain("text");
        await Assert.That(ofMap).DoesNotContain("ContainsKey").And.DoesNotContain("Contains");
        await Assert.That(ofElement).Contains("v");
        await Assert.That(inShape).Contains("locales").And.Contains("texts");
        await Assert.That(inShape).DoesNotContain("locales: { id }");
    }

    [Test]
    public async Task A_bytes_has_a_length_and_no_method()
    {
        const string File = "module shop\nentity File { id: Int @primary; content: Bytes }\n";

        var labels = Asked.Labels(
            File + "query q() { from f in File select { size = f.content.| } }"
        );
        var taken = Asked.Labels(File + "query q() { from f in File select { size = length(|) } }");

        await Assert.That(labels).IsEmpty();
        await Assert.That(taken).Contains("f");
    }

    [Test]
    public async Task A_query_that_reads_no_table_is_offered_functions_where_a_value_is_written()
    {
        const string Body =
            "function same(v: Uuid): Uuid = postgres::;same($v);\nquery q() { select { x = | } }";

        var with = Asked.Labels(Tenant + Body);
        var without = Asked.Labels("module shop\n" + Body);

        await Assert.That(with).Contains("same").And.Contains("session.tenant_id");
        await Assert.That(without).Contains("same").And.DoesNotContain("session.tenant_id");
    }

    // 'skip', 'take' and 'when' take the name of a parameter.
    [Test]
    public async Task No_session_value_or_function_is_offered_where_a_parameter_is_named()
    {
        const string Unit =
            "entity Product { id: Int @primary }\nfunction next(v: Int): Int = postgres::;next($v);\n"
            + "query q(size: Int, top: Int? = null) { from p in Product ";

        var skip = Asked.Labels(Tenant + Unit + "skip | select p }");
        var guard = Asked.Labels(Tenant + Unit + "take size when | select p }");

        await Assert.That(skip).Contains("size").And.DoesNotContain("session.tenant_id");
        await Assert.That(skip).DoesNotContain("next");
        await Assert.That(guard).IsEquivalentTo(["top"]);
    }

    // Only a condition of a policy and a default read the session among the annotations.
    [Test]
    public async Task Nothing_is_offered_after_the_word_session_where_it_is_not_read()
    {
        var inColumn = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @column(session.|) }"
        );

        var inCheck = Asked.Labels(
            Tenant + "entity Product { id: Int @primary; tenant: Uuid @check(tenant == session.|) }"
        );

        // Of a policy, only the condition reads it: 'name:' is a text.
        var inPolicyName = Asked.Labels(
            Tenant
                + ""
                + "entity Product { id: Int @primary; tenant: Uuid; rules { policy(tenant == session.tenant_id, name: session.|) } }"
        );

        await Assert.That(inPolicyName).IsEmpty();
        await Assert.That(inColumn).IsEmpty();
        await Assert.That(inCheck).IsEmpty();
    }

    // Feature 069.
    [Test]
    public async Task The_command_of_a_policy_is_offered_once_it_has_a_role()
    {
        var of = Asked.Labels(ProductWithRule("postgres::policy(true, to: \"janitor\", |);"));
        var general = Asked.Labels(ProductWithRule("postgres::policy(true, |);"));

        var written = Asked.Labels(
            ProductWithRule("postgres::policy(true, to: \"janitor\", for: \"select\", |);")
        );

        await Assert.That(of).IsEquivalentTo(["for", "name"]);
        await Assert.That(general).Contains("to").And.DoesNotContain("for");
        await Assert.That(written).IsEquivalentTo(["name"]);
    }

    [Test]
    [Arguments("for: |")]
    [Arguments("for: sel|")]
    public async Task The_four_commands_are_offered_after_for(string argument)
    {
        var list = Asked.At(
            ProductWithRule($"postgres::policy(true, to: \"janitor\", {argument});")
        );

        await Assert
            .That(list.Items.Select(x => x.Text))
            .IsEquivalentTo(["\"delete\"", "\"insert\"", "\"select\"", "\"update\""]);
    }

    // Feature 082.
    [Test]
    public async Task Force_is_offered_on_general_postgres_policy_and_not_with_to_or_on_plain_policy()
    {
        var general = Asked.Labels(
            VenueWithRule("postgres::policy(tenant == session.tenant_id, |);")
        );

        var plain = Asked.Labels(VenueWithRule("policy(tenant == session.tenant_id, |);"));

        var withRole = Asked.Labels(VenueWithRule("postgres::policy(true, to: \"janitor\", |);"));

        var afterForce = Asked.Labels(
            VenueWithRule("postgres::policy(tenant == session.tenant_id, force: true, |);")
        );

        await Assert.That(general).IsEquivalentTo(["force", "name", "to"]);
        await Assert.That(plain).DoesNotContain("force");
        await Assert.That(withRole).DoesNotContain("force");
        await Assert.That(afterForce).IsEquivalentTo(["name"]);
    }

    [Test]
    [Arguments("force: |")]
    [Arguments("force: tr|")]
    public async Task True_is_offered_after_force(string argument)
    {
        var list = Asked.At(
            VenueWithRule($"postgres::policy(tenant == session.tenant_id, {argument});")
        );

        await Assert.That(list.Items.Select(x => x.Text)).IsEquivalentTo(["true"]);

        var onPlain = Asked.Labels(
            VenueWithRule($"policy(tenant == session.tenant_id, {argument});")
        );

        var withRole = Asked.Labels(
            VenueWithRule($"postgres::policy(true, to: \"janitor\", {argument});")
        );

        await Assert.That(onPlain).IsEmpty();
        await Assert.That(withRole).IsEmpty();
    }

    // Only a policy takes 'for:'.
    [Test]
    [Arguments("check(id > 1, for: |);")]
    [Arguments("unique(id, for: |);")]
    public async Task No_command_is_offered_in_another_annotation(string rule)
    {
        var list = Asked.At(ProductWithRule(rule));

        await Assert.That(list.Items.Select(x => x.Text)).DoesNotContain("\"select\"");
    }

    [Test]
    public async Task A_query_in_the_shape_of_an_item_is_offered_the_members_of_its_own_rows()
    {
        var labels = Asked.Labels(
            Catalogue
                + "}\n\nquery q(locale: String) { from p in Product "
                + "select { name = p.names[locale] { text, others = (from o in Product select o { | }) } } }"
        );

        await Assert.That(labels).Contains("id").And.DoesNotContain("rank");
    }

    // A query over values that an entity holds is refused; they are read by the methods of the collection.
    [Test]
    public async Task A_collection_of_values_read_from_an_entity_is_no_source_of_a_query()
    {
        const string Holders = """

                locales: Set<String>(from: Label, value: locale);
                labels: Set<Label>;
            }

            """;

        var bare = InQuery(Holders, "select { x = (from v in |) }");
        var afterDot = InQuery(Holders, "select { x = (from v in p.|) }");

        await Assert.That(bare).Contains("p.labels").And.DoesNotContain("p.locales");
        await Assert.That(afterDot).Contains("labels").And.DoesNotContain("locales");
    }

    // A member of a composition without a name is a path, and a query without 'from' has none.
    [Test]
    public async Task Nothing_is_offered_for_the_name_of_a_member_of_a_query_that_reads_no_table()
    {
        var labels = Asked.Labels(Tenant + "query q() { select { | } }");

        await Assert.That(labels).IsEmpty();
    }

    [Test]
    public async Task A_session_value_takes_a_scalar_of_another_file_of_the_module()
    {
        var labels = Asked.Labels(
            "module shop\nsession tenant_id: |",
            "module shop\nscalar Code extending String"
        );

        await Assert.That(labels).Contains("Code");
    }

    [Test]
    public async Task A_session_value_takes_a_scalar_that_extends_an_alias()
    {
        var labels = Asked.Labels(
            "module shop\nalias Text = String\nscalar Code extending Text\nsession tenant_id: |"
        );

        await Assert.That(labels).Contains("Code");
    }

    private static IReadOnlyList<string> InQuery(string holders, string select) =>
        Asked.Labels(Catalogue + holders + "query q() { from p in Product " + select + " }");

    private static string ProductWithRule(string rule) =>
        $$"""
            {{Tenant}}
            entity Product {
              id: Int @primary;
              tenant: Uuid;

              rules {
                {{rule}}
              }
            }
            """;

    private static string VenueWithRule(string rule) =>
        $$"""
            {{Tenant}}
            entity Venue {
              id: Int @primary;
              tenant: Uuid;

              rules {
                {{rule}}
              }
            }
            """;
}
