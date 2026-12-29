using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 089: reading typed optional values inside a <c>Json</c> document.</summary>
public sealed class JsonValueTests
{
    [Test]
    public async Task Nested_keys_emit_case_guarded_jsonb_on_PostgreSQL_and_provider_functions_on_SQLite()
    {
        var generated = Generate(
            """
            query orders_of(city: String) {
              from e in Event
              where e.payload["customer"]["city"] as String == city
              select e { id, total = e.payload["total"] as Decimal }
            }
            """
        );

        await Assert.That(generated).Contains("jsonb_typeof");
        await Assert.That(generated).Contains("-> 'customer' -> 'city'");
        await Assert.That(generated).DoesNotContain("jsonb_extract_path");
        await Assert.That(generated).Contains("goodb_json_string(");
        await Assert.That(generated).Contains("goodb_json_decimal(");
        await Assert.That(generated).Contains("decimal? Total");
    }

    [Test]
    [Arguments("String", "string?")]
    [Arguments("Bool", "bool?")]
    [Arguments("Byte", "byte?")]
    [Arguments("Short", "short?")]
    [Arguments("Int", "int?")]
    [Arguments("Long", "long?")]
    [Arguments("Float", "float?")]
    [Arguments("Double", "double?")]
    [Arguments("Decimal", "decimal?")]
    public async Task All_nine_types_are_supported_and_always_optional(
        string dslType,
        string clrType
    )
    {
        var result = Run(
            $$"""
            query read_one() {
              from e in Event
              select e { id, value = e.payload["v"] as {{dslType}} }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));
        await Assert.That(generated).Contains($"{clrType} Value");
    }

    [Test]
    public async Task Supports_coalesce_null_test_let_reference_join_order_distinct_and_mutations()
    {
        var result = Run(
            """
            query full_features(city: String, limit_total: Decimal) {
              from n in Note
              let doc = n.event.payload
              let parsed_city = doc["customer"]["city"] as String
              join e in Event on n.event.payload["ref_id"] as Int == e.code
              left join opt in Event on n.parent.id == opt.id
              where parsed_city == city
                && n.parent.payload["flag"] as Bool is not null
                && opt?.payload["kind"] as String is not null
                && (doc["total"] as Decimal ?? 0) >= limit_total
                && (doc["name"] as String).Trim() == "ada"
              order by doc["total"] as Decimal descending
              select distinct n {
                id,
                city = parsed_city,
                total = doc["total"] as Decimal,
                fallback_city = doc["customer"]["city"] as String ?? "none",
                tag = n.parent.payload["tag"] as String
              }
            }

            mutation backfill(city: String, fallback: String) {
              update Event e
              where e.payload["customer"]["city"] as String == city
                && e.payload["missing"] as String is null
              set {
                e.optional_city = e.payload["customer"]["city"] as String
                e.required_city = e.payload["customer"]["city"] as String ?? fallback
              }
            }

            mutation prune(kind: String) {
              delete Event e
              where e.payload["kind"] as String == kind
            }

            mutation add_from_doc(id: Uuid, code: Int, doc: Json) {
              insert Event e {
                e.id = id
                e.code = code
                e.payload = doc
                e.raw = "{}"
                e.optional_city = doc["city"] as String
                e.required_city = doc["city"] as String ?? "unknown"
              }
            }

            mutation upsert_conditional(id: Uuid, code: Int, doc: Json, version: Int) {
              insert Event e matched by e.code {
                e.id = id
                e.code = code
                e.payload = doc
                e.raw = "{}"
                e.required_city = "new"
              }
              else update if e.payload["version"] as Int < version {
                e.payload = doc
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Scalar_and_alias_extending_Json_are_readable()
    {
        var result = Run(
            """
            scalar Body extending Json;
            alias PayloadAlias = Json;

            entity CustomDoc {
              id: Uuid @primary;
              body: Body;
              aliased: PayloadAlias?;
            }

            query read_custom() {
              from d in CustomDoc
              select d {
                id,
                a = d.body["a"] as String,
                b = d.aliased["b"] as Int
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Into_record_requires_optional_member_unless_coalesced()
    {
        const string records = """
            namespace App;

            public sealed record OptionalSummary(decimal? Total);

            public sealed record RequiredSummary(decimal Total);
            """;

        var optionalErrors = GeneratedCodeCompilation.Errors(
            SchemaWith(
                """
                query q() {
                  from e in Event
                  select { total = e.payload["total"] as Decimal } into App.OptionalSummary
                }
                """
            ),
            records
        );

        var requiredWithoutCoalesceErrors = GeneratedCodeCompilation.Errors(
            SchemaWith(
                """
                query q_bad() {
                  from e in Event
                  select { total = e.payload["total"] as Decimal } into App.RequiredSummary
                }
                """
            ),
            records
        );

        var coalescedErrors = GeneratedCodeCompilation.Errors(
            SchemaWith(
                """
                query q_fallback() {
                  from e in Event
                  select { total = e.payload["total"] as Decimal ?? 0 } into App.RequiredSummary
                }
                """
            ),
            records
        );

        await Assert.That(optionalErrors).IsEmpty();
        await Assert.That(requiredWithoutCoalesceErrors.Select(x => x.Id)).Contains("CS1503");
        await Assert.That(coalescedErrors).IsEmpty();
    }

    [Test]
    public async Task Assigning_json_value_without_coalesce_to_required_member_is_refused()
    {
        var ids = DiagnosticIds(
            """
            mutation m(id: Uuid) {
              update Event e where e.id == id set {
                e.required_city = e.payload["city"] as String
              }
            }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM065"]);
    }

    [Test]
    [Arguments("query q() { from e in Event where e.payload[\"city\"] == \"SP\" select e }")]
    [Arguments(
        "query q() { from e in Event select e { id, c = e.payload[\"customer\"][\"city\"] } }"
    )]
    [Arguments("query q() { from e in Event let p = e.payload select e { id, c = p[\"city\"] } }")]
    [Arguments(
        "query q() { from e in Event select e { id, c = (e.payload ?? \"{}\")[\"city\"] } }"
    )]
    public async Task Missing_as_type_reports_ORM670(string unit)
    {
        var diagnostics = Run(unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM670"]);
        await Assert.That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture)).Contains("as");
    }

    [Test]
    [Arguments("Uuid")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Date")]
    [Arguments("Time")]
    [Arguments("Json")]
    [Arguments("JsonText")]
    [Arguments("Bytes")]
    [Arguments("Char")]
    [Arguments("UnknownType")]
    [Arguments("billing.Money")]
    public async Task Unsupported_target_type_reports_ORM671_and_names_supported_types(string type)
    {
        var diagnostics = Run(
            $$"""
            query q() {
              from e in Event
              select e { id, v = e.payload["x"] as {{type}} }
            }
            """
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM671"]);
        var message = diagnostics[0].GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("String");
        await Assert.That(message).Contains("Decimal");
    }

    [Test]
    [Arguments("query q() { from e in Event select e { id, v = e.payload[0] as Int } }")]
    [Arguments(
        "query q(k: String) { from e in Event select e { id, v = e.payload[k] as String } }"
    )]
    [Arguments(
        "query q() { from e in Event select e { id, v = e.payload[e.required_city] as String } }"
    )]
    [Arguments(
        "query q() { from e in Event select e { id, v = e.payload[\"items\"][0] as String } }"
    )]
    [Arguments("query q() { from e in Event select e { id, v = e.payload[0] } }")]
    public async Task Non_literal_key_reports_ORM672(string unit)
    {
        await Assert.That(DiagnosticIds(unit)).IsEquivalentTo(["ORM672"]);
    }

    [Test]
    [Arguments("query q() { from e in Event select e { id, v = e.raw[\"city\"] as String } }")]
    [Arguments("query q() { from e in Event select e { id, v = e.raw[\"city\"] } }")]
    [Arguments("query q() { from e in Event where e.raw[\"a\"][\"b\"] as Int == 1 select e }")]
    public async Task JsonText_reports_ORM673_and_advises_Json(string unit)
    {
        var diagnostics = Run(unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM673"]);
        await Assert.That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture)).Contains("Json");
    }

    [Test]
    [Arguments(
        "entity Bad { id: Uuid @primary; label: String; payload: Json; rules { check(label != \"\" && payload[\"total\"] as Decimal > 0); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; label: String; payload: Json; rules { postgres::check(label != \"\" && payload[\"total\"] as Decimal > 0); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; label: String; payload: Json; rules { sqlite::check(label != \"\" && payload[\"total\"] as Decimal > 0); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json @check(payload[\"total\"] as Decimal > 0); }"
    )]
    [Arguments(
        "session tenant: String; entity Bad { id: Uuid @primary; payload: Json; rules { postgres::policy(payload[\"tenant\"] as String == session::tenant); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json; rules { index(id, where: payload[\"active\"] as Bool == true); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json; rules { unique(id, where: payload[\"active\"] as Bool == true); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json; rules { index(payload[\"city\"] as String); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json; rules { index(payload[\"city\"] as String desc); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json; rules { unique(payload[\"city\"] as String); } }"
    )]
    [Arguments(
        "entity Bad { id: Uuid @primary; payload: Json; city: String? @default(payload[\"city\"] as String); }"
    )]
    public async Task Forbidden_schema_contexts_report_ORM674(string declaration)
    {
        var diagnostics = Run(declaration).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM674"]);
    }

    [Test]
    public async Task Indexing_non_json_in_index_rule_does_not_report_ORM674()
    {
        var diagnostics = Run(
            "entity Bad { id: Uuid @primary; labels: Map<String, String>; rules { index(labels[\"k\"]); } }"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).DoesNotContain("ORM674");
    }

    [Test]
    [Arguments("query q() { from e in Event select e { id, v = e.payload as String } }")]
    [Arguments("query q() { from e in Event select e { id, v = e.raw as String } }")]
    [Arguments("query q() { from e in Event select e { id, v = e.labels[\"k\"] as String } }")]
    [Arguments(
        "query q() { from e in Event select e { id, v = e.required_city[\"k\"] as String } }"
    )]
    [Arguments("query q() { from e in Event select e { id, v = e.code as Decimal } }")]
    public async Task Misplaced_as_reports_ORM675(string unit)
    {
        await Assert.That(DiagnosticIds(unit)).IsEquivalentTo(["ORM675"]);
    }

    [Test]
    [Arguments(
        "mutation m(id: Uuid) { update Event e where e.id == id set { e.payload[\"city\"] = \"SP\" } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Event e where e.id == id set { e.payload[\"city\"] = null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, city: String?) { update Event e where e.id == id set { e.payload[\"city\"] = city } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Event e where e.id == id set { e.payload[\"customer\"][\"city\"] = \"SP\" } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Event e where e.id == id set { e.raw[\"city\"] = \"SP\" } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Event e where e.id == id set { e.raw[\"city\"] = null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, code: Int) { insert Event e { e.id = id, e.code = code, e.payload[\"city\"] = \"SP\", e.raw = \"{}\", e.required_city = \"SP\" } }"
    )]
    public async Task Writing_inside_json_reports_ORM676(string unit)
    {
        await Assert.That(DiagnosticIds(unit)).IsEquivalentTo(["ORM676"]);
    }

    [Test]
    [Arguments(
        "query q() { from e in Event select e { id, v = e.payload[\"name\"] as String.Length } }"
    )]
    [Arguments(
        "query q() { from e in Event select e { id, v = e.payload[\"name\"] as String.Trim() } }"
    )]
    public async Task Member_after_as_without_parentheses_is_syntax_error_not_ORM671(string unit)
    {
        var ids = DiagnosticIds(unit);

        await Assert.That(ids).DoesNotContain("ORM671");
        await Assert.That(ids).Contains("ORM001");
    }

    [Test]
    public async Task Chained_keys_on_table_backed_map_write_are_refused()
    {
        var diagnostics = Run(
            """
            entity Catalog {
              id: Uuid @primary;
              items: Map<String, String>(table: "catalog_items");
            }

            mutation set_item(id: Uuid) {
              update Catalog c where c.id == id set { c.items["a"]["b"] = "x" }
            }
            """
        ).Diagnostics;

        await Assert.That(diagnostics).IsNotEmpty();

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("chained keys");
    }

    [Test]
    public async Task As_on_set_collection_reports_ORM675_without_calling_it_a_map()
    {
        var diagnostics = Run(
            """
            entity Tagged {
              id: Uuid @primary;
              tags: Set<String>;
            }

            query q() {
              from t in Tagged
              select t { id, v = t.tags["k"] as String }
            }
            """
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM675"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .DoesNotContain("Map");
    }

    [Test]
    public async Task Word_as_stays_free_as_a_name()
    {
        var result = Run(
            """
            entity Tag {
              id: Uuid @primary;
              as: String;
            }

            query read_as(as: String) {
              from t in Tag
              where t.as == as
              select t { id, as }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static string Generate(string units) =>
        string.Join("\n", Run(units).GeneratedTrees.Select(x => x.ToString()));

    private static string[] DiagnosticIds(string units) =>
        [.. Run(units).Diagnostics.Select(x => x.Id)];

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", SchemaWith(units)))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static string SchemaWith(string units) =>
        $$"""
            module app;

            entity Event {
              id: Uuid @primary;
              code: Int @unique;
              payload: Json;
              raw: JsonText;
              required_city: String;
              optional_city: String?;
              labels: Map<String, String>;
            }

            entity Note {
              id: Uuid @primary;
              event: Event;
              parent: Event?;
            }

            {{units}}
            """;
}
