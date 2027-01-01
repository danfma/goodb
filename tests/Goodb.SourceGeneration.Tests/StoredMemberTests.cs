using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 116: a computed member that the database keeps in a column.</summary>
public sealed class StoredMemberTests
{
    private const string Payment = """
        module shop

        function plain(value: String): String = "plain"
        function server_only(value: String): String = postgres::"server_only"

        entity Shop { id: Int @primary; name: String }

        entity Payment {
          id: Int @primary
          tenant_id: Int
          total: Decimal(12, 2)
          fee: Decimal?
          amount: Int
          code: String
          note: String?
          tag: String @postgres::column_type("citext")
          paid_at: DateTime?
          created_at: DateTime
          shop: Shop
          rules { RULES }
        }

        """;

    private const string Moment =
        "extension Payment { moment @stored { this.paid_at ?? this.created_at } }\n";

    [Test]
    [Arguments(
        "moment @stored { this.paid_at ?? this.created_at }",
        "\"moment\" timestamptz GENERATED ALWAYS AS (COALESCE(\"paid_at\", \"created_at\")) STORED NOT NULL"
    )]
    [Arguments(
        "moment: DateTime @stored { this.paid_at ?? this.created_at }",
        "\"moment\" timestamptz GENERATED ALWAYS AS (COALESCE(\"paid_at\", \"created_at\")) STORED NOT NULL"
    )]
    [Arguments(
        "moment @stored @column(\"at\") { this.paid_at ?? this.created_at }",
        "\"at\" timestamptz GENERATED ALWAYS AS (COALESCE(\"paid_at\", \"created_at\")) STORED NOT NULL"
    )]
    [Arguments(
        "net @stored { this.total - this.fee }",
        "\"net\" numeric GENERATED ALWAYS AS (\"total\" - \"fee\") STORED,"
    )]
    [Arguments(
        "doubled @stored { this.amount * 2 } again @stored { this.doubled + 1 }",
        "\"again\" integer GENERATED ALWAYS AS ((\"amount\" * 2) + 1) STORED NOT NULL"
    )]
    [Arguments(
        "of_shop @stored { this.shop.id * 2 }",
        "GENERATED ALWAYS AS (\"shop_id\" * 2) STORED"
    )]
    public async Task The_table_has_the_column(string members, string expected)
    {
        var extension = $"extension Payment {{ {members} }}";

        await Assert.That(Said(extension)).IsEqualTo(string.Empty);
        await Assert.That(Generated(extension)).Contains(expected);
    }

    [Test]
    [Arguments("late @stored { this.created_at < now() }", "now()")]
    [Arguments("fixed @stored { 42 }", "same value")]
    [Arguments("dear @stored { this.total > 10 }", "SQLite")]
    [Arguments("there @stored { server_only(this.code) }", "SQLite")]
    [Arguments("lower_tag @stored { this.tag + \"x\" }", "citext")]
    [Arguments(
        "local @stored { (this.created_at in zone \"America/Sao_Paulo\").date }",
        "time zone"
    )]
    public async Task What_no_column_keeps_is_refused(string member, string why)
    {
        var said = Said($"extension Payment {{ {member} }}");

        await Assert.That(said).StartsWith("ORM710");
        await Assert.That(said).DoesNotContain("\n");
        await Assert.That(said).Contains(why);
    }

    // What the column would be made from is of the type that the annotation says, which PostgreSQL converts or not.
    [Test]
    [Arguments("Uuid", "text", "this.a ?? this.b", "uuid")]
    [Arguments("Uuid", "varchar(36)", "this.a", "uuid")]
    [Arguments("Uuid", "char(36)", "this.b != this.a ? this.a : this.b", "uuid")]
    [Arguments("Decimal", "text\", force: true", "this.a", "numeric")]
    [Arguments("DateTime", "timestamp\", force: true", "this.a", "timestamptz")]
    [Arguments("String", "citext", "this.a", "text")]
    [Arguments("Char", "char(1)\", force: true", "this.a", "text")]
    public async Task A_column_that_the_database_does_not_make_of_what_it_reads_is_refused(
        string type,
        string column,
        string body,
        string kept
    )
    {
        var said = string.Join("\n", Filled.Diagnostics(Typed(type, column, body)));

        await Assert.That(said).StartsWith("ORM710");
        await Assert.That(said).DoesNotContain("\n");
        await Assert.That(said).Contains(column.Split('"')[0]);
        await Assert.That(said).Contains($"would be {kept}");
    }

    [Test]
    [Arguments("Int", "bigint", "this.a ?? this.b")]
    [Arguments("Int", "numeric", "this.a")]
    [Arguments("Int", "smallint\", force: true", "this.a")]
    [Arguments("Int", "quantity\", force: true", "this.a")]
    [Arguments("Long", "numeric", "this.a * 2")]
    [Arguments("Decimal", "numeric(9,2)", "this.a")]
    [Arguments("Float", "float8", "this.a ?? this.b")]
    [Arguments("String", "varchar(9)", "this.a")]
    [Arguments("Char", "varchar(1)", "this.a")]
    [Arguments("Uuid", "uuid", "this.a")]
    [Arguments("Uuid", "text", "this.a == this.b")]
    [Arguments("Uuid", "text", "this.a is null ? 1 : 2")]
    public async Task A_column_that_the_database_makes_of_what_it_reads_is_taken(
        string type,
        string column,
        string body
    ) => await Assert.That(Filled.Diagnostics(Typed(type, column, body))).IsEmpty();

    [Test]
    [Arguments("String", "citext", "text")]
    [Arguments("Uuid", "text", "uuid")]
    public async Task So_is_what_a_function_of_the_database_gives(
        string type,
        string column,
        string kept
    )
    {
        var said = Said(
            $"@pure function made_of(value: String): {type} @postgres::column_type(\"{column}\") = \"made_of\"\n"
                + "extension Payment { made @stored { made_of(this.code) } }"
        );

        await Assert.That(said).StartsWith("ORM710");
        await Assert.That(said).DoesNotContain("\n");

        await Assert
            .That(said)
            .Contains($"{column}, and the column that PostgreSQL keeps would be {kept}");
    }

    // SQLite has none of these types, and gives the two columns the same one.
    [Test]
    [Arguments("Uuid", "text")]
    [Arguments("String", "citext")]
    public async Task The_type_says_nothing_where_the_project_runs_on_sqlite_alone(
        string type,
        string column
    )
    {
        var told = GeneratorTestHarness
            .CreateDriver(
                new TestOptionsProvider(new() { [TestOptionsProvider.Databases] = "Sqlite" }),
                [
                    new TestAdditionalText(
                        "schema/shop.goql",
                        Typed(type, column, "this.a ?? this.b")
                    ),
                ]
            )
            .RunGenerators(CSharpCompilation.Create("Kept"))
            .GetRunResult()
            .Diagnostics.Select(x => x.Id);

        await Assert.That(told).DoesNotContain("ORM710");
    }

    [Test]
    [Arguments(
        "@materialized\nview Sold { from p in Payment select { p.id; p.amount } }",
        "Sold",
        "view"
    )]
    [Arguments("external entity Old { id: Int @primary; amount: Int }", "Old", "external")]
    public async Task What_has_no_table_of_the_module_is_refused(
        string declaration,
        string owner,
        string why
    )
    {
        var said = Said(
            $"{declaration}\nextension {owner} {{ twice @stored {{ this.amount * 2 }} }}"
        );

        await Assert.That(said).StartsWith("ORM710");
        await Assert.That(said).Contains(why);
    }

    [Test]
    [Arguments("extension Int { twice @stored { this * 2 } }", "ORM710")]
    [Arguments("extension Payment { twice @stored(1) { this.amount * 2 } }", "no argument")]
    [Arguments("extension Payment { twice @column(\"t\") { this.amount * 2 } }", "@stored")]
    [Arguments("extension Payment { twice @unique { this.amount * 2 } }", "@unique")]
    [Arguments("entity Other { id: Int @primary; size: Int @stored }", "@stored")]
    [Arguments(
        "extension Payment { twice @stored @column(\"code\") { this.amount * 2 } }",
        "ORM013"
    )]
    public async Task The_annotation_goes_where_a_column_can_be(string text, string expected)
    {
        var said = Said(text);

        await Assert.That(said).Contains(expected);
        await Assert.That(said).DoesNotContain("\n");
    }

    [Test]
    public async Task The_entity_of_another_module_is_refused()
    {
        var said = Filled.DiagnosticsOfSchemas(
            ("schema/shop.goql", "module shop\nentity Sale { id: Int @primary; total: Int }"),
            (
                "schema/report.goql",
                "module report\nextension shop.Sale { twice @stored { this.total * 2 } }"
            )
        );

        await Assert.That(string.Join("\n", said)).StartsWith("ORM710");
    }

    [Test]
    public async Task A_trait_gives_its_entities_the_column()
    {
        const string schema =
            "module shop\n"
            + "trait Priced { total: Int }\n"
            + "extension Priced { twice @stored { this.total * 2 } }\n"
            + "entity Sale extending Priced { id: Int @primary }\n"
            + "entity Item extending Priced { id: Int @primary }\n";

        await Assert.That(string.Join("\n", Filled.Diagnostics(schema))).IsEqualTo(string.Empty);

        await Assert
            .That(Plain(Filled.Generated(schema, "")).Split("(\"total\" * 2) STORED").Length)
            .IsGreaterThanOrEqualTo(5);
    }

    [Test]
    [Arguments(
        "index(tenant_id, moment);",
        "\"payment_tenant_id_moment_idx\" ON \"shop\".\"payment\" (\"tenant_id\", \"moment\")"
    )]
    [Arguments(
        "unique(tenant_id, moment);",
        "CONSTRAINT \"payment_tenant_id_moment_key\" UNIQUE (\"tenant_id\", \"moment\")"
    )]
    [Arguments("postgres::index(tenant_id, include: (moment));", "INCLUDE (\"moment\")")]
    [Arguments("index(later);", "((\"moment\" > ")]
    public async Task An_index_is_over_the_column(string rule, string expected)
    {
        var extension =
            Moment + "extension Payment { later { this.moment > \"2026-01-01T00:00:00Z\" } }\n";

        await Assert.That(Said(extension, rule)).IsEqualTo(string.Empty);
        await Assert.That(Generated(extension, rule)).Contains(expected);
    }

    [Test]
    public async Task What_reads_the_member_reads_the_column()
    {
        const string query =
            "query recent(tenant: Int) { from p in Payment where p.tenant_id == tenant && p.moment > \"2026-01-01T00:00:00Z\" "
            + "order by p.moment descending select { p.id; p.moment } }";

        var generated = Generated(Moment + query);

        await Assert.That(Said(Moment + query)).IsEqualTo(string.Empty);
        await Assert.That(generated).Contains("ORDER BY \"p\".\"moment\" DESC");
        await Assert.That(generated).Contains("SELECT \"p\".\"id\", \"p\".\"moment\"");
    }

    // The type of the entity, what it selects and what it writes are those of the same member without '@stored'.
    [Test]
    public async Task The_entity_and_what_writes_it_have_no_such_member()
    {
        const string units =
            "query all() { from p in Payment select p }\n"
            + "mutation pay(id: Int, at: DateTime) { update Payment p where p.id == id set { p.paid_at = at } returning p }\n";

        await Assert.That(Said(Moment + units)).IsEqualTo(string.Empty);

        var kept = Generated(Moment + units);
        var computed = Generated(Moment.Replace(" @stored", "") + units);

        await Assert.That(WithoutTheTable(kept)).IsEqualTo(WithoutTheTable(computed));
    }

    // What tells one item of a list from another is what each 'unique' reads, and one over the column reads what it is computed from.
    [Test]
    public async Task A_list_that_is_written_past_a_unique_over_it_is_told_apart_as_without_the_column()
    {
        const string units = """
            record NewMark { id: Int; tenant_id: Int; paid_at: DateTime?; created_at: DateTime }
            entity Mark { id: Int @primary; tenant_id: Int; paid_at: DateTime?; created_at: DateTime; rules { unique(tenant_id, moment) } }
            extension Mark { moment @stored { this.paid_at ?? this.created_at } }
            mutation add(rows: List<NewMark>) {
              insert Mark m from row in rows {
                m.id = row.id; m.tenant_id = row.tenant_id; m.paid_at = row.paid_at; m.created_at = row.created_at
              } else discard
              returning m
              order by row
            }
            """;

        await Assert.That(Said(units)).IsEqualTo(string.Empty);

        var written = Inserts(Generated(units));

        await Assert.That(written).Contains("\"paid_at\"");
        await Assert.That(written).IsEqualTo(Inserts(Generated(units.Replace(" @stored", ""))));
    }

    // #419: what is meant for all tenants is so over a member that the table keeps too.
    [Test]
    [Arguments("unique(twice)", true)]
    [Arguments("unique(twice, across_tenants: true)", false)]
    [Arguments("unique(tenant_id, twice)", false)]
    public async Task A_unique_over_it_that_crosses_tenants_is_told_unless_it_is_meant(
        string rule,
        bool isTold
    )
    {
        var schema =
            "module shop\nsession tenant_id: Uuid\n"
            + "entity Sale { id: Int @primary; tenant_id: Uuid; total: Int; "
            + $"rules {{ postgres::policy(tenant_id == session.tenant_id); {rule} }} }}\n"
            + "extension Sale { twice @stored { this.total * 2 } }\n";

        var told = Filled.Run(schema, "").Diagnostics.Select(x => x.Id);

        await Assert.That(told).IsEquivalentTo(isTold ? ["ORM361"] : System.Array.Empty<string>());
    }

    [Test]
    public async Task Nobody_writes_it()
    {
        const string write =
            "mutation pay(id: Int, at: DateTime) { update Payment p where p.id == id set { p.moment = at } }";

        await Assert.That(Said(Moment + write)).StartsWith("ORM374");
        await Assert.That(Said(Moment + write)).DoesNotContain("\n");

        await Assert
            .That(Said(Moment + write))
            .IsEqualTo(Said(Moment.Replace(" @stored", "") + write));
    }

    private static string Typed(string type, string column, string body)
    {
        var annotation = column.Contains('"') ? column : column + "\"";

        return $"module shop\nentity Item {{ id: Int @primary; b: {type}; a: {type}? @postgres::column_type(\"{annotation}) }}\n"
            + $"extension Item {{ made @stored {{ {body} }} }}";
    }

    private static string Inserts(string generated) =>
        string.Join(
            "\n",
            generated.Split('\n').Where(x => x.Contains("INSERT INTO", StringComparison.Ordinal))
        );

    private static string WithoutTheTable(string generated) =>
        string.Join(
            "\n",
            generated
                .Split('\n')
                .Where(x =>
                    !x.Contains("CREATE TABLE", StringComparison.Ordinal)
                    // The snapshot of the table has its columns too.
                    && !x.Contains("Member = \"moment\"", StringComparison.Ordinal)
                    // The sources are there as they are written.
                    && !x.Contains("new(\"schema/", StringComparison.Ordinal)
                )
        );

    private static string Said(string text, string rules = "index(tenant_id, amount);") =>
        string.Join("\n", Filled.Diagnostics(Schema(rules), text));

    private static string Generated(string text, string rules = "index(tenant_id, amount);") =>
        Plain(Filled.Generated(Schema(rules), text));

    private static string Plain(string generated) =>
        generated.Replace("\\\"", "\"").Replace("\"\"", "\"");

    private static string Schema(string rules) => Payment.Replace("RULES", rules);
}
