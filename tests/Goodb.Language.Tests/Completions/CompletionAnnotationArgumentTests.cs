using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Annotations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039 / issue #12: every annotation of AnnotationCatalog offers only what it accepts across member, scalar,
// entity, and trait declarations (plus reference, collection, value collection, abstract entity, alias, extension,
// module, session, function, and dangling targets), and never offers entity members where only a literal or named
// option goes.
public sealed class CompletionAnnotationArgumentTests
{
    // The functions of a text, which a check calls (124).
    private const string OfACheck = "upper,lower,trim,length,contains,starts_with,ends_with";

    private const string Preamble = """
        module shop;

        session tenant_id: Uuid;

        function next_id(): Uuid = postgres::"gen_random_uuid";

        entity Account { id: Uuid @primary; }

        """;

    private const string EntityBody = """
        {
            id: Int @primary;
            code: String;
            amount: Int;
            tenant: Uuid;
            account: Account?;
        }
        """;

    private const string TraitBody = """
        {
            code: String;
            amount: Int;
            tenant: Uuid;
            account: Account?;
        }
        """;

    [Test]
    [Arguments("@check(lower(|) == code)", "code,upper,lower,trim")]
    [Arguments("@check(contains(code, |))", "code,upper,lower,trim")]
    [Arguments("@check(length(|) > 1)", "code,upper,lower,trim")]
    [Arguments("@check(lower(code) == |)", "id,code,amount,tenant,account," + OfACheck)]
    [Arguments("@check(amount > 0 && |)", "id,code,amount,tenant,account," + OfACheck)]
    [Arguments("@check(std.|)", OfACheck)]
    [Arguments("@check(lower(std.|) == code)", "upper,lower,trim")]
    [Arguments("@check(contains(code, std.|))", "upper,lower,trim")]
    [Arguments("@check(lower(code, std.|) == code)", "")]
    [Arguments("@check(lower(code) == std.|)", OfACheck)]
    [Arguments("@check(code in |)", "")]
    public async Task A_check_offers_the_functions_that_it_calls(string annotation, string expected)
    {
        var offered = Asked.Labels(
            Preamble
                + $"entity Ticket {{ id: Int @primary; code: String {annotation}; amount: Int; tenant: Int; account: Int }}"
        );

        await Assert
            .That(offered)
            .IsEquivalentTo(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    // Derives coverage directly from the four test matrices so every catalog annotation is tested on all four targets.
    [Test]
    public async Task Every_annotation_in_the_catalog_is_covered_in_all_four_target_matrices()
    {
        var catalogNames = AnnotationCatalog
            .Definitions.Select(x => x.Name)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        foreach (
            var matrix in new[] { ValueMemberCases(), ScalarCases(), EntityCases(), TraitCases() }
        )
        {
            var covered = matrix
                .Select(x => AnnotationNameOf(x.Annotation))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            await Assert.That(covered).IsEquivalentTo(catalogNames);
        }
    }

    [Test]
    [MethodDataSource(nameof(ValueMemberCases))]
    public async Task Every_annotation_on_a_value_member_offers_only_its_valid_arguments(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(
            Preamble
                + $"entity Order {{ id: Int @primary; code: String {annotation}; amount: Int; tenant: Uuid; account: Account?; }}"
        );

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [MethodDataSource(nameof(ScalarCases))]
    public async Task Every_annotation_on_a_scalar_offers_only_its_valid_arguments(
        string annotation,
        string expected
    )
    {
        // Include an entity named Code to ensure scalar @check(|) never leaks members of an unrelated entity.
        var labels = Asked.Labels(
            Preamble
                + "entity Code { id: Int @primary; label: String; }\n"
                + $"scalar Code extending String {annotation};"
        );

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [MethodDataSource(nameof(EntityCases))]
    public async Task Every_annotation_on_an_entity_offers_only_its_valid_arguments(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + Declared(annotation, "entity Order", EntityBody));

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [MethodDataSource(nameof(TraitCases))]
    public async Task Every_annotation_on_a_trait_offers_only_its_valid_arguments(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + Declared(annotation, "trait Auditable", TraitBody));

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("tenant: Uuid @default(|);", "next_id,session.tenant_id")]
    [Arguments("tenant: Uuid @default(session.tenant_id, |);", "")]
    [Arguments("tenant: Uuid @default(session.tenant_id, session.|);", "")]
    [Arguments("tenant: Uuid @default(session.tenant_id, shop.|);", "")]
    [Arguments("tenant: Uuid @default(next_id(1 |));", "")]
    [Arguments("tenant: Uuid @default(count(|));", "")]
    [Arguments("created: DateTime @default(std.now(|));", "")]
    [Arguments("created: DateTime @default(std.now |);", "")]
    [Arguments("created: DateTime @default(std.|);", "now")]
    [Arguments("tenant: Uuid @default(shop::next_id |);", "")]
    [Arguments("tenant: Uuid @default(shop::|);", "")]
    [Arguments("tenant: Uuid @default(shop.shop.|);", "")]
    [Arguments("tenant: Uuid @default(foo: session.|);", "")]
    [Arguments("tenant: Uuid @default(foo: shop.|);", "")]
    [Arguments("created: DateTime @default(foo: std.|);", "")]
    [Arguments("tenant: Uuid @postgres::default(|);", "")]
    public async Task Default_offers_values_only_at_valid_argument_positions(
        string member,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + $"entity Order {{ id: Int @primary; {member} }}");

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("price: Money @default(|);")]
    [Arguments("price: Money @default(session.|);")]
    [Arguments("price: Money @default(shop.|);")]
    public async Task Default_on_a_declared_record_member_offers_nothing(string member)
    {
        var labels = Asked.Labels(
            Preamble
                + $"record Money {{ amount: Int; }}\nentity Order {{ id: Int @primary; {member} }}"
        );

        await Assert.That(labels).IsEmpty();
    }

    [Test]
    public async Task Default_suppresses_cross_module_non_value_types_and_honors_local_scalar_shadowing()
    {
        var crossModuleTrait = Asked.Labels(
            Preamble + "entity Order { id: Int @primary; x: shared.Auditable @default(|); }",
            "module shared;\ntrait Auditable { code: String; }"
        );

        var crossModuleAbstract = Asked.Labels(
            Preamble + "entity Order { id: Int @primary; x: shared.Base @default(session.|) }",
            "module shared\nabstract entity Base { id: Int @primary }"
        );

        var ambiguousEntity = Asked.Labels(
            Preamble + "entity Order { id: Int @primary; x: Shared @default(|); }",
            "module first;\nentity Shared { id: Int @primary; }",
            "module second;\nentity Shared { id: Int @primary; }"
        );

        var scalarShadowingOtherModuleEntity = Asked.Labels(
            Preamble
                + "entity Order { id: Int @primary; x: Token @default(|); }\nscalar Token extending Uuid;",
            "module other;\nentity Token { id: Int @primary; }"
        );

        await Assert.That(crossModuleTrait).IsEmpty();
        await Assert.That(crossModuleAbstract).IsEmpty();
        await Assert.That(ambiguousEntity).IsEmpty();
        await Assert.That(scalarShadowingOtherModuleEntity).Contains("next_id");
        await Assert.That(scalarShadowingOtherModuleEntity).Contains("session.tenant_id");
    }

    [Test]
    [Arguments("entity Order { id: Int @primary; account: Account @when_deleted(|); }")]
    [Arguments("trait Owned { account: Account @when_deleted(|); }")]
    public async Task When_deleted_offers_its_options_on_entity_and_trait_references(
        string declaration
    )
    {
        var labels = Asked.Labels(Preamble + declaration);

        await Assert.That(labels).IsEquivalentTo(["delete", "null", "restrict"]);
    }

    [Test]
    [Arguments("account: Account @default(|);", "")]
    [Arguments("account: Account @default(session.|);", "")]
    [Arguments("account: Account @default(shop.|);", "")]
    [Arguments("account: Account @unique(|);", "name")]
    [Arguments("account: Account @column(|);", "")]
    [Arguments("account: Account @index(|);", "name")]
    [Arguments("accounts: Set<Account> @index(|);", "")]
    [Arguments("accounts: Set<Account> @column(|);", "")]
    [Arguments("tags: Set<String> @max_length(|);", "")]
    [Arguments("tags: Set<String> @max_length(10, |);", "")]
    [Arguments("tags: Set<String> @unique(|);", "")]
    [Arguments("tags: Set<String> @default(|);", "")]
    [Arguments("account: Account @when_deleted(shop.|);", "")]
    [Arguments("account: Account @when_deleted(foo::|);", "")]
    [Arguments("title: str @policy(session.|);", "")]
    [Arguments("tags: Set<String> @index(|);", "name")]
    public async Task Reference_collection_and_value_collection_members_offer_only_valid_arguments(
        string member,
        string expected
    )
    {
        var labels = Asked.Labels(
            Preamble + $"entity Order {{ id: Int @primary; code: String; {member} }}"
        );

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@table(|)\nabstract entity Base { code: String; }", "")]
    [Arguments(
        "abstract entity Base { code: String; rules { unique(|); } }",
        "code,length,lower,trim,upper"
    )]
    [Arguments("alias Label = String @max_length(|);", "")]
    [Arguments("alias Label = String @max_length(10, |);", "")]
    [Arguments("alias Label = String @unique(|);", "")]
    [Arguments("scalar Token extending Uuid @default(|);", "")]
    [Arguments("postgres::extension pg_trgm @schema(|);", "")]
    [Arguments("postgres::extension pg_trgm @table(|);", "")]
    [Arguments("@policy(|)\nrecord Item { code: String; }", "")]
    [Arguments("@policy(session.|)\nrecord Item { code: String; }", "")]
    [Arguments("@policy(|)\nquery q() { from a in Account select a }", "")]
    [Arguments("@policy(session.|)\nquery q() { from a in Account select a }", "")]
    [Arguments("@policy(session.|)\ncommand c() { }", "")]
    [Arguments("@policy(session.|)\nsession other: Uuid;", "")]
    [Arguments("@policy(|)\nfunction f(): Int = \"f\";", "")]
    [Arguments("@policy(|)\npostgres::extension pg_trgm;", "")]
    [Arguments("@policy(session.|)\nscalar Code", "")]
    [Arguments("@policy(session.|)\nscalar", "")]
    [Arguments("entity Order { @policy(session.|)\n code: }", "")]
    [Arguments("entity Order { @policy(session.|); }", "")]
    [Arguments("entity Order { @policy(session.|) }", "")]
    [Arguments("entity Order { @policy(|) }", "")]
    [Arguments("entity Order { @policy(|) rules { } }", "")]
    [Arguments("entity Order { @policy(session.|)\n titles: Set<String>(from: ); }", "")]
    [Arguments("@policy(session.|)\nentity", "")]
    public async Task Abstract_entity_alias_and_extension_offer_only_valid_arguments(
        string declaration,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + declaration);

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@|\nfunction f(): Int = \"f\";", "pure")]
    [Arguments("@|\npostgres::extension pg_trgm;", "table")]
    public async Task Annotation_name_completion_still_works_above_function_and_extension(
        string declaration,
        string offered
    )
    {
        var labels = Asked.Labels(Preamble + declaration);

        await Assert.That(labels).Contains(offered);
    }

    [Test]
    [Arguments("primary(|);", "id,code,amount,tenant,account")]
    [Arguments("unique(|);", "id,code,amount,tenant,account,length,lower,trim,upper")]
    [Arguments("postgres::index(code, include: (|));", "id,amount,tenant,account")]
    [Arguments("postgres::policy(true, force: |);", "true")]
    [Arguments("table(|);", "")]
    [Arguments("max_length(10, |);", "")]
    public async Task Entity_rules_block_offers_valid_argument_completions(
        string rule,
        string expected
    )
    {
        var labels = Asked.Labels(
            Preamble
                + $"entity Order {{ id: Int @primary; code: String; amount: Int; tenant: Uuid; account: Account?; rules {{ {rule} }} }}"
        );

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("tenant: Uuid @default(|);", "")]
    [Arguments("tenant: Uuid @default(session.|);", "")]
    [Arguments("tenant: Uuid @default(shop.|);", "")]
    [Arguments("code: String @primary(|);", "")]
    [Arguments("code: String @unique(|);", "")]
    [Arguments("code: String @concurrency(|);", "")]
    [Arguments("code: String @index(|);", "")]
    [Arguments("code: String @postgres::index(|);", "")]
    [Arguments("code: String @postgres::index(using: |);", "")]
    [Arguments("code: String @max_length(10, |);", "name")]
    [Arguments("@default(|)", "")]
    [Arguments("@primary(|)", "")]
    [Arguments("code: String; rules { unique(|); }", "")]
    [Arguments("code: String; rules { postgres::policy(true, force: |); }", "")]
    [Arguments("tags: Set<String> @index(|);", "")]
    [Arguments("tags: Set<String> @postgres::index(|);", "")]
    [Arguments("tags: Set<String> @postgres::index(using: |);", "")]
    public async Task Record_members_and_body_offer_only_valid_record_arguments(
        string body,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + $"record Item {{ {body} }}");

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    public async Task Invalid_bracket_list_elsewhere_in_file_does_not_suppress_unrelated_completions()
    {
        var secondQuery = Asked.Labels(
            Preamble
                + $"entity Order {EntityBody}\n"
                + "query bad() { from o in Order where o.amount in [(1)] select o }\n"
                + "query good() { from o in Order where o.| select o }"
        );

        var qualifiedTypeBeforeBadQuery = Asked.Labels(
            Preamble
                + "entity Order { id: Int @primary; account: shop.| }\n"
                + "query bad() { from o in Order where o.id in [(1)] select o }"
        );

        await Assert.That(secondQuery).Contains("amount");
        await Assert.That(qualifiedTypeBeforeBadQuery).Contains("Account");
    }

    [Test]
    [Arguments("@max_length(|)", "")]
    [Arguments("@range(|)", "")]
    [Arguments("@range(1, |)", "")]
    [Arguments("@csharp(|)", "")]
    [Arguments("@check(|)", OfACheck)]
    [Arguments("@index(where: amount is |)", "")]
    [Arguments("@index(where: amount > 0, |)", "")]
    [Arguments("@index(where: amount > 0, language: |)", "")]
    [Arguments("@index(language: |)", "")]
    [Arguments("@index(|)", "name")]
    [Arguments("@postgres::index(|)", "name,using")]
    [Arguments("@postgres::index(include: id, |)", "")]
    [Arguments("@unique(|)", "name")]
    [Arguments("@unique(where: amount is |)", "")]
    [Arguments("@unique(where: amount > 0, |)", "")]
    [Arguments("@policy(|)", "session.tenant_id")]
    public async Task Dangling_annotations_without_a_declaration_respect_positional_and_condition_expectations(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + annotation);

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@range(1, |)", "")]
    [Arguments("@range(1, 10, |)", "name")]
    [Arguments("@length(1, |)", "")]
    [Arguments("@length(1, 10, |)", "name")]
    [Arguments("@one_of(1, |)", "name")]
    [Arguments("@max(10, |)", "name")]
    [Arguments("@min(0, |)", "name")]
    [Arguments("@max_exclusive(10, |)", "name")]
    [Arguments("@min_exclusive(0, |)", "name")]
    [Arguments("@max_length(10, |)", "name")]
    [Arguments("@min_length(1, |)", "name")]
    [Arguments("@regex(\"^a$\", |)", "name")]
    [Arguments("@max_length(10, name: |)", "")]
    [Arguments("@max_length(10, std.|)", "")]
    [Arguments("@max_length(10 |)", "")]
    [Arguments("@column(\"col\", |)", "")]
    [Arguments("@postgres::column_type(\"text\", |)", "force")]
    [Arguments("@postgres::column_type(\"text\", force: |)", "true,false")]
    [Arguments("@postgres::column_type(\"text\", force: true, force: |)", "")]
    [Arguments("@postgres::column_type(force: |)", "")]
    [Arguments("@index(code, |)", "")]
    [Arguments("@index(where: |)", "")]
    [Arguments("@index(where: amount is |)", "")]
    [Arguments("@index(where: amount > 0, |)", "")]
    [Arguments("@postgres::index(include: id, |)", "")]
    [Arguments("@primary(id, |)", "")]
    [Arguments("@primary(\"x\", |)", "")]
    [Arguments("@unique(code, |)", "")]
    [Arguments("@unique(where: |)", "")]
    [Arguments("@unique(\"x\", |)", "")]
    [Arguments("@unique(foo.|)", "")]
    [Arguments("@unique(std.now(|))", "")]
    [Arguments("@concurrency(id, |)", "")]
    [Arguments("@concurrency(1, |)", "")]
    public async Task Positional_and_named_value_positions_on_members_offer_only_expected_arguments(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(
            Preamble + $"entity Order {{ id: Int @primary; code: String {annotation}; }}"
        );

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@unique(code, name: |)", "")]
    [Arguments("@unique(code, name: (|))", "")]
    [Arguments("@unique(code |)", "")]
    [Arguments("@unique(code.|)", "")]
    [Arguments("@unique(shop.|)", "")]
    [Arguments("@unique(std.|)", "length,lower,trim,upper")]
    [Arguments("@unique(std.now(|))", "")]
    [Arguments("@unique(where: |)", "")]
    [Arguments("@unique(where: amount is |)", "")]
    [Arguments("@unique(code, where: amount > 0, where: |)", "")]
    [Arguments("@primary(id, name: |)", "")]
    [Arguments("@primary(code.|)", "")]
    [Arguments("@primary(shop.|)", "")]
    [Arguments("@index(code, name: |)", "")]
    [Arguments("@index(code |)", "")]
    [Arguments("@index(code.|)", "")]
    [Arguments("@index(shop.|)", "")]
    [Arguments("@index(code, foo::|)", "")]
    [Arguments("@index(where: |)", "")]
    [Arguments("@index(where: amount is |)", "")]
    [Arguments("@index(code, where: code.|)", "")]
    [Arguments("@index(code, where: shop.|)", "")]
    [Arguments("@index(code, where: (amount > 0 |))", "")]
    [Arguments("@index(code, where: amount in |)", "")]
    [Arguments("@index(code, where: amount in [|])", "")]
    [Arguments("@index(code, where: amount in [amount |])", "")]
    [Arguments("@index(code, where: \"amount > 0\" |)", "")]
    [Arguments("@index(code, where: |, language: \"sql\")", "")]
    [Arguments("@postgres::index(code, include: shop.|)", "")]
    [Arguments("@postgres::index(code, include: id, include: |)", "")]
    [Arguments("@postgres::index(code, using: (|))", "")]
    [Arguments("@postgres::index(code, using: \"btree\", using: |)", "")]
    [Arguments("@postgres::index(using: |)", "")]
    [Arguments("@postgres::index(code, name: \"ix\" |)", "")]
    [Arguments("@check(amount > 0, name: |)", "")]
    [Arguments("@check(name: \"c\", |)", "")]
    [Arguments("@check(language: |)", "")]
    [Arguments("@check(amount > 0, language: \"goql\", language: |)", "")]
    [Arguments("@check(amount > 0 |)", "")]
    [Arguments("@check((amount > 0 |))", "")]
    [Arguments("@check(amount > std.now(|))", "")]
    [Arguments("@check(\"amount > 0\" |)", "")]
    [Arguments("@check(code.|)", "")]
    [Arguments("@check(shop.|)", "")]
    [Arguments("@check(amount in |)", "")]
    [Arguments("@check(amount in [|])", "")]
    [Arguments("@check(amount in [(|)])", "")]
    [Arguments("@check(amount in [1 |])", "")]
    [Arguments("@check(amount in [amount |])", "")]
    [Arguments("@check(amount > 0, language: (|))", "")]
    [Arguments("@check(|, language: \"sql\")", "")]
    [Arguments("@policy(true |)", "")]
    [Arguments("@policy((amount > 0 |))", "")]
    [Arguments("@policy(code.|)", "")]
    [Arguments("@policy(shop.|)", "")]
    [Arguments("@policy(amount in |)", "")]
    [Arguments("@policy(amount in [|])", "")]
    [Arguments("@policy(amount in [(|)])", "")]
    [Arguments("@policy(amount in [session.|])", "")]
    [Arguments("@policy(amount in [amount |])", "")]
    [Arguments("@table(schema: |)", "")]
    [Arguments("@table(schema: (|))", "")]
    [Arguments("@table(shop.|)", "")]
    [Arguments("@table(\"orders\" |)", "")]
    [Arguments("@sqlite::policy(|)", "")]
    [Arguments("@sqlite::policy(session.|)", "")]
    [Arguments("@sqlite::index(code, where: |)", "")]
    [Arguments("@postgres::primary(|)", "")]
    [Arguments("@foo::primary(|)", "")]
    [Arguments("@policy(true, |)", "name")]
    [Arguments("@policy(true, to: \"r\", |)", "name")]
    [Arguments("@postgres::policy(name: \"p\", |)", "")]
    [Arguments("@postgres::policy(force: |)", "")]
    [Arguments("@postgres::policy(true, name: |)", "")]
    [Arguments("@postgres::policy(true, to: |)", "")]
    [Arguments("@postgres::policy(true, to: (|))", "")]
    [Arguments("@postgres::policy(true, to: (\"r\", |))", "")]
    [Arguments("@postgres::policy(true, to: (\"r\" |))", "")]
    [Arguments("@postgres::index(code, include: (id |))", "")]
    [Arguments("@policy(true, for: |)", "")]
    [Arguments("@postgres::policy(true, for: |)", "")]
    [Arguments("@postgres::policy(true, force: true, for: |)", "")]
    [Arguments("@postgres::policy(true, force: true, force: |)", "")]
    [Arguments("@postgres::policy(true, force: true, to: \"r\", |)", "name")]
    [Arguments("@postgres::policy(true, force: true, to: \"r\", for: |)", "")]
    [Arguments("@postgres::policy(true, to: \"r\", for: \"select\", for: |)", "")]
    [Arguments("@postgres::policy(true, to: \"r\", for: (|))", "")]
    [Arguments("@postgres::policy(true, to: \"r\", for: (\"select\", |))", "")]
    [Arguments("@postgres::policy(true, force: (|))", "")]
    public async Task Literal_and_disallowed_named_argument_values_offer_only_expected_options(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + Declared(annotation, "entity Order", EntityBody));

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    public async Task CSharp_converter_and_module_session_function_literals_and_scalar_partial_unique_offer_nothing()
    {
        var csharpConverter = Asked.Labels(
            Preamble + "scalar Email extending String @csharp(\"App.Email\", converter: |);"
        );

        var csharpMalformedConverter = Asked.Labels(
            Preamble + "scalar Email extending String @csharp(\"App.Email\", converter: (|));"
        );

        var scalarUniqueWhereArgs = Asked.Labels(
            Preamble + "scalar Code extending String @unique(where: value > 0, |);"
        );

        var scalarUniqueWhereCondition = Asked.Labels(
            Preamble + "scalar Code extending String @unique(where: value is |);"
        );

        var scalarUniqueWhereLanguage = Asked.Labels(
            Preamble + "scalar Code extending String @unique(where: value > 0, language: |);"
        );

        var moduleSchema = Asked.Labels("module shop @schema(|);");
        var sessionSetting = Asked.Labels("module shop;\nsession tenant: Uuid @setting(|);");

        var functionColumnType = Asked.Labels(
            "module shop;\nfunction f(a: String @postgres::column_type(|)): Int = \"f\";"
        );

        await Assert.That(csharpConverter).IsEmpty();
        await Assert.That(csharpMalformedConverter).IsEmpty();
        await Assert.That(scalarUniqueWhereArgs).IsEmpty();
        await Assert.That(scalarUniqueWhereCondition).IsEmpty();
        await Assert.That(scalarUniqueWhereLanguage).IsEmpty();
        await Assert.That(moduleSchema).IsEmpty();
        await Assert.That(sessionSetting).IsEmpty();
        await Assert.That(functionColumnType).IsEmpty();
    }

    [Test]
    [Arguments("@postgres::index(code, include: |)", "id,amount,tenant,account")]
    [Arguments("@postgres::index(code, include: (|))", "id,amount,tenant,account")]
    [Arguments("@postgres::index(code, include: (id, |))", "amount,tenant,account")]
    public async Task Postgres_index_include_offers_entity_members_without_argument_names(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + Declared(annotation, "entity Order", EntityBody));

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@check(amount > 0, language: |)", "\"goql\",\"sql\"")]
    [Arguments("@index(code, where: amount > 0, language: |)", "\"goql\",\"sql\"")]
    [Arguments("@postgres::index(code, using: |)", "\"btree\",\"hash\",\"gin\",\"gist\",\"brin\"")]
    public async Task Closed_option_arguments_offer_their_quoted_values(
        string annotation,
        string expected
    )
    {
        var texts = Asked
            .At(Preamble + Declared(annotation, "entity Order", EntityBody))
            .Items.Select(x => x.Text)
            .ToList();

        await Assert.That(texts).IsEquivalentTo(Split(expected));
    }

    [Test]
    public async Task Scalar_check_language_offers_only_goql_and_never_sql()
    {
        var texts = Asked
            .At(Preamble + "scalar Positive extending Int @check(\"value > 0\", language: |);")
            .Items.Select(x => x.Text)
            .ToList();

        await Assert.That(texts).IsEquivalentTo(["\"goql\""]);
    }

    public static IEnumerable<(string Annotation, string Expected)> ValueMemberCases() =>
        [
            ("@primary(|)", "name"),
            ("@concurrency(|)", "name"),
            ("@unique(|)", "name"),
            ("@check(|)", "id,code,amount,tenant,account," + OfACheck),
            ("@one_of(|)", ""),
            ("@max(|)", ""),
            ("@min(|)", ""),
            ("@max_exclusive(|)", ""),
            ("@min_exclusive(|)", ""),
            ("@max_length(|)", ""),
            ("@min_length(|)", ""),
            ("@length(|)", ""),
            ("@range(|)", ""),
            ("@regex(|)", ""),
            ("@column(|)", ""),
            ("@table(|)", ""),
            ("@materialized(|)", ""),
            ("@stored(|)", ""),
            ("@pure(|)", ""),
            ("@schema(|)", ""),
            ("@generated(|)", ""),
            ("@default(|)", ""),
            ("@policy(|)", ""),
            ("@postgres::policy(|)", ""),
            ("@setting(|)", ""),
            ("@postgres::column_type(|)", ""),
            ("@csharp(|)", ""),
            ("@index(|)", "name"),
            ("@postgres::index(|)", "name,using"),
            ("@postgres::no_overlap(|)", ""),
            ("@when_deleted(|)", ""),
            ("@checked_at(|)", ""),
            ("@foreign_key(|)", ""),
        ];

    public static IEnumerable<(string Annotation, string Expected)> ScalarCases() =>
        [
            ("@primary(|)", "name"),
            ("@concurrency(|)", "name"),
            ("@unique(|)", "name"),
            ("@check(|)", OfACheck),
            ("@one_of(|)", ""),
            ("@max(|)", ""),
            ("@min(|)", ""),
            ("@max_exclusive(|)", ""),
            ("@min_exclusive(|)", ""),
            ("@max_length(|)", ""),
            ("@min_length(|)", ""),
            ("@length(|)", ""),
            ("@range(|)", ""),
            ("@regex(|)", ""),
            ("@column(|)", ""),
            ("@table(|)", ""),
            ("@materialized(|)", ""),
            ("@stored(|)", ""),
            ("@pure(|)", ""),
            ("@schema(|)", ""),
            ("@generated(|)", ""),
            ("@default(|)", ""),
            ("@policy(|)", ""),
            ("@postgres::policy(|)", ""),
            ("@setting(|)", ""),
            ("@postgres::column_type(|)", ""),
            ("@csharp(|)", ""),
            ("@index(|)", ""),
            ("@postgres::index(|)", ""),
            ("@postgres::no_overlap(|)", ""),
            ("@when_deleted(|)", ""),
            ("@checked_at(|)", ""),
            ("@foreign_key(|)", ""),
        ];

    public static IEnumerable<(string Annotation, string Expected)> EntityCases() =>
        [
            ("@primary(|)", "id,code,amount,tenant,account"),
            ("@concurrency(|)", ""),
            ("@unique(|)", "id,code,amount,tenant,account,length,lower,trim,upper"),
            ("@check(|)", "id,code,amount,tenant,account," + OfACheck),
            ("@one_of(|)", ""),
            ("@max(|)", ""),
            ("@min(|)", ""),
            ("@max_exclusive(|)", ""),
            ("@min_exclusive(|)", ""),
            ("@max_length(|)", ""),
            ("@min_length(|)", ""),
            ("@length(|)", ""),
            ("@range(|)", ""),
            ("@regex(|)", ""),
            ("@column(|)", ""),
            ("@table(|)", "schema"),
            ("@materialized(|)", ""),
            ("@stored(|)", ""),
            ("@pure(|)", ""),
            ("@schema(|)", ""),
            ("@generated(|)", ""),
            ("@default(|)", ""),
            ("@policy(|)", "id,code,amount,tenant,account,session.tenant_id"),
            ("@postgres::policy(|)", "id,code,amount,tenant,account,session.tenant_id"),
            ("@setting(|)", ""),
            ("@postgres::column_type(|)", ""),
            ("@csharp(|)", ""),
            ("@index(|)", "id,code,amount,tenant,account,length,lower,trim,upper"),
            ("@postgres::index(|)", "id,code,amount,tenant,account,length,lower,trim,upper"),
            ("@postgres::no_overlap(|)", "id,code,amount,tenant,account"),
            ("@when_deleted(|)", ""),
            ("@checked_at(|)", ""),
            ("@foreign_key(|)", ""),
        ];

    public static IEnumerable<(string Annotation, string Expected)> TraitCases() =>
        [
            ("@primary(|)", "code,amount,tenant,account"),
            ("@concurrency(|)", ""),
            ("@unique(|)", "code,amount,tenant,account,length,lower,trim,upper"),
            ("@check(|)", "code,amount,tenant,account," + OfACheck),
            ("@one_of(|)", ""),
            ("@max(|)", ""),
            ("@min(|)", ""),
            ("@max_exclusive(|)", ""),
            ("@min_exclusive(|)", ""),
            ("@max_length(|)", ""),
            ("@min_length(|)", ""),
            ("@length(|)", ""),
            ("@range(|)", ""),
            ("@regex(|)", ""),
            ("@column(|)", ""),
            ("@table(|)", ""),
            ("@materialized(|)", ""),
            ("@stored(|)", ""),
            ("@pure(|)", ""),
            ("@schema(|)", ""),
            ("@generated(|)", ""),
            ("@default(|)", ""),
            ("@policy(|)", "code,amount,tenant,account,session.tenant_id"),
            ("@postgres::policy(|)", "code,amount,tenant,account,session.tenant_id"),
            ("@setting(|)", ""),
            ("@postgres::column_type(|)", ""),
            ("@csharp(|)", ""),
            ("@index(|)", "code,amount,tenant,account,length,lower,trim,upper"),
            ("@postgres::index(|)", "code,amount,tenant,account,length,lower,trim,upper"),
            ("@postgres::no_overlap(|)", "code,amount,tenant,account"),
            ("@when_deleted(|)", ""),
            ("@checked_at(|)", ""),
            ("@foreign_key(|)", ""),
        ];

    // A rule of an entity is written in its 'rules', without '@': in front of it, nothing is offered inside it (085).
    private static string Declared(string annotation, string declaration, string body) =>
        RuleNaming.IsEntityRule(AnnotationNameOf(annotation))
            ? $"{declaration} {body[..^1]} rules {{ {annotation[1..]}; }} }}"
            : $"{annotation}\n{declaration} {body}";

    private static string AnnotationNameOf(string written)
    {
        var withoutAt = written[1..written.IndexOf('(', StringComparison.Ordinal)];
        var separator = withoutAt.IndexOf("::", StringComparison.Ordinal);

        return separator < 0 ? withoutAt : withoutAt[(separator + 2)..];
    }

    private static string[] Split(string expected) =>
        expected.Split(',', StringSplitOptions.RemoveEmptyEntries);
}
