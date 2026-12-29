using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Annotations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039 / issue #12: every annotation of AnnotationCatalog offers only what it accepts across member, scalar,
// entity, and trait declarations, and never offers entity members where only a literal or named option goes.
public sealed class CompletionAnnotationArgumentTests
{
    private const string Preamble = """
        module shop;

        session tenant_id: Uuid;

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

    // Every annotation in AnnotationCatalog must appear in our catalog matrix so new annotations cannot skip tests.
    private static readonly HashSet<string> CoveredAnnotations =
    [
        "primary",
        "concurrency",
        "unique",
        "check",
        "one_of",
        "max",
        "min",
        "max_exclusive",
        "min_exclusive",
        "max_length",
        "min_length",
        "length",
        "range",
        "regex",
        "column",
        "table",
        "schema",
        "generated",
        "default",
        "policy",
        "setting",
        "column_type",
        "csharp",
        "index",
        "when_deleted",
    ];

    [Test]
    public async Task Every_annotation_in_the_catalog_is_covered_by_these_tests()
    {
        var catalogNames = AnnotationCatalog
            .Definitions.Select(x => x.Name)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var covered = CoveredAnnotations.OrderBy(x => x, StringComparer.Ordinal).ToList();

        await Assert.That(covered).IsEquivalentTo(catalogNames);
    }

    [Test]
    [Arguments("@primary(|)", "name")]
    [Arguments("@concurrency(|)", "name")]
    [Arguments("@unique(|)", "where,name")]
    [Arguments("@check(|)", "id,code,amount,tenant,account")]
    [Arguments("@one_of(|)", "")]
    [Arguments("@max(|)", "")]
    [Arguments("@min(|)", "")]
    [Arguments("@max_exclusive(|)", "")]
    [Arguments("@min_exclusive(|)", "")]
    [Arguments("@max_length(|)", "")]
    [Arguments("@min_length(|)", "")]
    [Arguments("@length(|)", "")]
    [Arguments("@range(|)", "")]
    [Arguments("@regex(|)", "")]
    [Arguments("@column(|)", "")]
    [Arguments("@table(|)", "")]
    [Arguments("@schema(|)", "")]
    [Arguments("@generated(|)", "")]
    [Arguments("@policy(|)", "")]
    [Arguments("@postgres::policy(|)", "")]
    [Arguments("@setting(|)", "")]
    [Arguments("@postgres::column_type(|)", "")]
    [Arguments("@csharp(|)", "")]
    [Arguments("@index(|)", "where,name,language")]
    [Arguments("@postgres::index(|)", "where,name,language,using,include")]
    [Arguments("@when_deleted(|)", "")]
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
    public async Task Default_and_when_deleted_offer_their_arguments_on_their_member_kinds_only()
    {
        var defaultOnUuid = Asked.Labels(
            Preamble + "entity Order { id: Int @primary; tenant: Uuid @default(|); }"
        );

        var defaultAfterValue = Asked.Labels(
            Preamble
                + "entity Order { id: Int @primary; tenant: Uuid @default(session::tenant_id, |); }"
        );

        var whenDeletedOnRef = Asked.Labels(
            Preamble + "entity Order { id: Int @primary; account: Account @when_deleted(|); }"
        );

        var whenDeletedOnTraitRef = Asked.Labels(
            Preamble + "trait Owned { account: Account @when_deleted(|); }"
        );

        await Assert.That(defaultOnUuid).IsEquivalentTo(["session::tenant_id"]);
        await Assert.That(defaultAfterValue).IsEmpty();
        await Assert.That(whenDeletedOnRef).IsEquivalentTo(["delete", "null"]);
        await Assert.That(whenDeletedOnTraitRef).IsEquivalentTo(["delete", "null"]);
    }

    [Test]
    [Arguments("@primary(|)", "name")]
    [Arguments("@concurrency(|)", "name")]
    [Arguments("@unique(|)", "name")]
    [Arguments("@check(|)", "")]
    [Arguments("@one_of(|)", "")]
    [Arguments("@max(|)", "")]
    [Arguments("@min(|)", "")]
    [Arguments("@max_exclusive(|)", "")]
    [Arguments("@min_exclusive(|)", "")]
    [Arguments("@max_length(|)", "")]
    [Arguments("@min_length(|)", "")]
    [Arguments("@length(|)", "")]
    [Arguments("@range(|)", "")]
    [Arguments("@regex(|)", "")]
    [Arguments("@column(|)", "")]
    [Arguments("@table(|)", "")]
    [Arguments("@schema(|)", "")]
    [Arguments("@generated(|)", "")]
    [Arguments("@default(|)", "")]
    [Arguments("@policy(|)", "")]
    [Arguments("@postgres::policy(|)", "")]
    [Arguments("@setting(|)", "")]
    [Arguments("@postgres::column_type(|)", "")]
    [Arguments("@csharp(|)", "")]
    [Arguments("@index(|)", "")]
    [Arguments("@postgres::index(|)", "")]
    [Arguments("@when_deleted(|)", "")]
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
    [Arguments("@primary(|)", "id,code,amount,tenant,account")]
    [Arguments("@concurrency(|)", "")]
    [Arguments("@unique(|)", "id,code,amount,tenant,account")]
    [Arguments("@check(|)", "id,code,amount,tenant,account")]
    [Arguments("@one_of(|)", "")]
    [Arguments("@max(|)", "")]
    [Arguments("@min(|)", "")]
    [Arguments("@max_exclusive(|)", "")]
    [Arguments("@min_exclusive(|)", "")]
    [Arguments("@max_length(|)", "")]
    [Arguments("@min_length(|)", "")]
    [Arguments("@length(|)", "")]
    [Arguments("@range(|)", "")]
    [Arguments("@regex(|)", "")]
    [Arguments("@column(|)", "")]
    [Arguments("@table(|)", "schema")]
    [Arguments("@schema(|)", "")]
    [Arguments("@generated(|)", "")]
    [Arguments("@default(|)", "")]
    [Arguments("@policy(|)", "id,code,amount,tenant,account,session::tenant_id")]
    [Arguments("@postgres::policy(|)", "id,code,amount,tenant,account,session::tenant_id")]
    [Arguments("@setting(|)", "")]
    [Arguments("@postgres::column_type(|)", "")]
    [Arguments("@csharp(|)", "")]
    [Arguments("@index(|)", "id,code,amount,tenant,account")]
    [Arguments("@postgres::index(|)", "id,code,amount,tenant,account")]
    [Arguments("@when_deleted(|)", "")]
    public async Task Every_annotation_on_an_entity_offers_only_its_valid_arguments(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + $"{annotation}\nentity Order {EntityBody}");

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@primary(|)", "code,amount,tenant,account")]
    [Arguments("@concurrency(|)", "")]
    [Arguments("@unique(|)", "code,amount,tenant,account")]
    [Arguments("@check(|)", "code,amount,tenant,account")]
    [Arguments("@one_of(|)", "")]
    [Arguments("@max(|)", "")]
    [Arguments("@min(|)", "")]
    [Arguments("@max_exclusive(|)", "")]
    [Arguments("@min_exclusive(|)", "")]
    [Arguments("@max_length(|)", "")]
    [Arguments("@min_length(|)", "")]
    [Arguments("@length(|)", "")]
    [Arguments("@range(|)", "")]
    [Arguments("@regex(|)", "")]
    [Arguments("@column(|)", "")]
    [Arguments("@table(|)", "")]
    [Arguments("@schema(|)", "")]
    [Arguments("@generated(|)", "")]
    [Arguments("@default(|)", "")]
    [Arguments("@policy(|)", "code,amount,tenant,account,session::tenant_id")]
    [Arguments("@postgres::policy(|)", "code,amount,tenant,account,session::tenant_id")]
    [Arguments("@setting(|)", "")]
    [Arguments("@postgres::column_type(|)", "")]
    [Arguments("@csharp(|)", "")]
    [Arguments("@index(|)", "code,amount,tenant,account")]
    [Arguments("@postgres::index(|)", "code,amount,tenant,account")]
    [Arguments("@when_deleted(|)", "")]
    public async Task Every_annotation_on_a_trait_offers_only_its_valid_arguments(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + $"{annotation}\ntrait Auditable {TraitBody}");

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    [Arguments("@range(1, |)", "")]
    [Arguments("@range(1, 10, |)", "name")]
    [Arguments("@length(1, |)", "name")]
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
    [Arguments("@column(\"col\", |)", "")]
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
    [Arguments("@primary(id, name: |)", "")]
    [Arguments("@index(code, name: |)", "")]
    [Arguments("@check(amount > 0, name: |)", "")]
    [Arguments("@table(schema: |)", "")]
    [Arguments("@postgres::policy(true, name: |)", "")]
    [Arguments("@postgres::policy(true, to: |)", "")]
    [Arguments("@postgres::policy(true, to: (|))", "")]
    [Arguments("@postgres::policy(true, to: (\"r\", |))", "")]
    public async Task Literal_named_argument_values_never_offer_entity_members_or_argument_names(
        string annotation,
        string expected
    )
    {
        var labels = Asked.Labels(Preamble + $"{annotation}\nentity Order {EntityBody}");

        await Assert.That(labels).IsEquivalentTo(Split(expected));
    }

    [Test]
    public async Task CSharp_converter_value_and_module_and_session_and_function_literals_offer_nothing()
    {
        var csharpConverter = Asked.Labels(
            Preamble + "scalar Email extending String @csharp(\"App.Email\", converter: |);"
        );

        var moduleSchema = Asked.Labels("module shop @schema(|);");
        var sessionSetting = Asked.Labels("module shop;\nsession tenant: Uuid @setting(|);");

        var functionColumnType = Asked.Labels(
            "module shop;\nfunction f(a: String @postgres::column_type(|)): Int = \"f\";"
        );

        await Assert.That(csharpConverter).IsEmpty();
        await Assert.That(moduleSchema).IsEmpty();
        await Assert.That(sessionSetting).IsEmpty();
        await Assert.That(functionColumnType).IsEmpty();
    }

    [Test]
    [Arguments("@postgres::index(code, include: |)")]
    [Arguments("@postgres::index(code, include: (|))")]
    [Arguments("@postgres::index(code, include: (id, |))")]
    public async Task Postgres_index_include_offers_entity_members_without_argument_names(
        string annotation
    )
    {
        var labels = Asked.Labels(Preamble + $"{annotation}\nentity Order {EntityBody}");

        await Assert.That(labels).IsEquivalentTo(["id", "code", "amount", "tenant", "account"]);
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
            .At(Preamble + $"{annotation}\nentity Order {EntityBody}")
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

    private static string[] Split(string expected) =>
        expected.Split(',', StringSplitOptions.RemoveEmptyEntries);
}
