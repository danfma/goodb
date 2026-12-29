using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 080 Part 1: <c>returning … order by row</c> on inserts from a list.</summary>
public sealed class OrderedInsertTests
{
    private const string Schema = """
        module app;

        session tenant: Int;

        function next_code(): Uuid = postgres::"pg_catalog.gen_random_uuid";

        entity Venue { tenant_id: Int; id: Int; name: String; rules { primary(tenant_id, id); } }

        entity Shift {
          id: Int @primary;
          tenant_id: Int;
          venue: Venue? by (tenant_id shared, id);
          code: String @unique;
          name: String;
          optional_code: String? @unique;
          active: Bool @default(true);
          version: Int @concurrency;
        }

        entity Tagged {
          id: Int @primary;
          code: String;
          active: Bool;

          rules {
            unique(code, where: active);
          }
        }

        entity Step {
          id: Long @primary @generated;
          label: String @unique;
        }

        entity DefaultKeyed {
          id: Uuid @primary @default(next_code());
          name: String;
        }

        entity TenantScoped {
          tenant_id: Int @default(session::tenant);
          id: Int;
          name: String;

          rules {
            primary(tenant_id, id);
          }
        }

        entity Keyless {
          name: String;
        }

        entity CaseInsensitive {
          id: Int @primary;
          code: String @unique @postgres::column_type("citext");
          label: String;
        }

        record NewShift { id: Int; code: String; name: String; optional_code: String?; }
        record NewTagged { id: Int; code: String; active: Bool; }
        record NewStep { label: String; }
        record NewStepWithId { id: Long; label: String; }
        record NewDefaultKeyed { name: String; }
        record NewTenantScoped { id: Int; name: String; }
        record NewKeyless { name: String; }
        record NewCaseInsensitive { id: Int; code: String; label: String; }
        """;

    [Test]
    public async Task Ordered_list_inserts_compile_across_key_kinds_and_conflicts()
    {
        const string Units = """
            mutation add_shifts(tenant_id: Int, venue: Venue, shifts: List<NewShift>) {
              insert Shift s from row in shifts {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = venue
                s.code = row.code
                s.name = row.name
              }
              returning s
              order by row
            }

            mutation add_shifts_without_key(tenant_id: Int, venue: Venue, shifts: List<NewShift>) {
              insert Shift s from row in shifts {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = venue
                s.code = row.code
                s.name = row.name
              }
              returning s.name
              order by row
            }

            mutation upsert_shifts(tenant_id: Int, venue: Venue, shifts: List<NewShift>) {
              insert Shift s from row in shifts matched by s.code {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = venue
                s.code = row.code
                s.name = row.name
              }
              else update { s.name = row.name }
              returning s
              order by row
            }

            mutation ignore_shifts(tenant_id: Int, venue: Venue, shifts: List<NewShift>) {
              insert Shift s from row in shifts matched by s.code {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = venue
                s.code = row.code
                s.name = row.name
              }
              else discard
              returning s
              order by row
            }

            mutation add_steps(steps: List<NewStep>) {
              insert Step s from row in steps { s.label = row.label }
              returning s.label
              order by row
            }

            mutation overwrite_steps(steps: List<NewStepWithId>) {
              insert Step s from row in steps { overwrite s.id = row.id s.label = row.label }
              returning s
              order by row
            }

            mutation add_default_keyed(items: List<NewDefaultKeyed>) {
              insert DefaultKeyed d from row in items { d.name = row.name }
              returning d
              order by row
            }

            mutation add_tenant_scoped(items: List<NewTenantScoped>) {
              insert TenantScoped t from row in items { t.id = row.id t.name = row.name }
              returning t
              order by row
            }

            mutation upsert_case_insensitive(items: List<NewCaseInsensitive>) {
              insert CaseInsensitive c from row in items matched by c.code { c.id = row.id c.code = row.code c.label = row.label }
              else update { c.label = row.label }
              returning c
              order by row
            }

            mutation add_steps_atomic(steps: List<NewStep>) {
              atomic {
                insert Step s from row in steps { s.label = row.label }
                returning s
                order by row
              }
            }

            mutation open_and_add_shifts(tenant_id: Int, id: Int, name: String, shifts: List<NewShift>) {
              with v = (insert Venue x { x.tenant_id = tenant_id x.id = id x.name = name })
              insert Shift s from row in shifts {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = v
                s.code = row.code
                s.name = row.name
              }
              returning s
              order by row
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        var generated = Filled.Generated(Schema, Units);

        await Assert.That(generated).Contains("WITH __written AS (INSERT INTO \"app\".\"step\"");
        await Assert.That(generated).Contains("ORDER BY __written.__ord");
        await Assert.That(generated).DoesNotContain("nextval");
        await Assert.That(generated).Contains("WITH __input AS MATERIALIZED");
        await Assert.That(generated).Contains("LEFT JOIN (SELECT __k0");
        await Assert.That(generated).Contains("goodb-ordered-row-unmatched");
    }

    [Test]
    [Arguments("order by row.name")]
    [Arguments("order by s.name")]
    [Arguments("order by s")]
    [Arguments("order by row ascending")]
    [Arguments("order by row descending")]
    [Arguments("order by row asc")]
    [Arguments("order by row desc")]
    [Arguments("order by row, s.name")]
    public async Task ORM578_refuses_anything_but_the_item_alias(string orderBy)
    {
        var unit = $$"""
            mutation add(steps: List<NewStep>) {
              insert Step s from row in steps { s.label = row.label }
              returning s
              {{orderBy}}
            }
            """;

        var ids = Filled.Diagnostics(Schema, unit).Select(CodeOf).ToList();

        await Assert.That(ids).Contains("ORM578");
    }

    [Test]
    [Arguments(
        "mutation add(label: String) { insert Step s { s.label = label } returning s order by s }"
    )]
    [Arguments(
        "mutation add(steps: List<NewStep>) { insert Step s from row in steps { s.label = row.label } order by row }"
    )]
    [Arguments(
        "mutation add(steps: List<NewStep>) { insert Step s from row in steps { s.label = row.label } order by row returning s }"
    )]
    [Arguments(
        "mutation put(id: Long, label: String) { update Step s where s.id == id set { s.label = label } returning s order by s }"
    )]
    [Arguments("mutation drop(id: Long) { delete Step s where s.id == id returning s order by s }")]
    public async Task ORM579_refuses_order_by_without_list_insert_and_returning(string unit)
    {
        var ids = Filled.Diagnostics(Schema, unit).Select(CodeOf).ToList();

        await Assert.That(ids).Contains("ORM579");
    }

    [Test]
    public async Task ORM580_refuses_order_by_on_entity_without_primary_key()
    {
        const string Unit = """
            mutation add(items: List<NewKeyless>) {
              insert Keyless k from row in items { k.name = row.name }
              returning k
              order by row
            }
            """;

        var ids = Filled.Diagnostics(Schema, Unit).Select(CodeOf).ToList();

        await Assert.That(ids).Contains("ORM580");
    }

    [Test]
    public async Task ORM582_refuses_update_with_order_by_on_optional_target_or_partial_index()
    {
        const string OptionalTarget = """
            mutation upsert(tenant_id: Int, venue: Venue, shifts: List<NewShift>) {
              insert Shift s from row in shifts matched by s.optional_code {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = venue
                s.code = row.code
                s.name = row.name
                s.optional_code = row.optional_code
              }
              else update { s.name = row.name }
              returning s
              order by row
            }
            """;

        const string PartialIndexTarget = """
            mutation upsert(items: List<NewTagged>) {
              insert Tagged t from row in items matched by t.code {
                t.id = row.id
                t.code = row.code
                t.active = row.active
              }
              else update { t.active = row.active }
              returning t
              order by row
            }
            """;

        const string UnorderedOptional = """
            mutation upsert(tenant_id: Int, venue: Venue, shifts: List<NewShift>) {
              insert Shift s from row in shifts matched by s.optional_code {
                s.tenant_id = tenant_id
                s.id = row.id
                s.venue = venue
                s.code = row.code
                s.name = row.name
                s.optional_code = row.optional_code
              }
              else update { s.name = row.name }
              returning s
            }
            """;

        const string UnorderedPartial = """
            mutation upsert(items: List<NewTagged>) {
              insert Tagged t from row in items matched by t.code {
                t.id = row.id
                t.code = row.code
                t.active = row.active
              }
              else update { t.active = row.active }
              returning t
            }
            """;

        await Assert
            .That(Filled.Diagnostics(Schema, OptionalTarget).Select(CodeOf))
            .Contains("ORM582");
        await Assert
            .That(Filled.Diagnostics(Schema, PartialIndexTarget).Select(CodeOf))
            .Contains("ORM582");
        await Assert.That(Filled.Diagnostics(Schema, UnorderedOptional)).IsEmpty();
        await Assert.That(Filled.Diagnostics(Schema, UnorderedPartial)).IsEmpty();
    }

    [Test]
    public async Task Method_documentation_reflects_order_by_and_ignore()
    {
        var ordered = Documentation(
            "mutation add(steps: List<NewStep>) { insert Step s from row in steps { s.label = row.label } returning s order by row }"
        );

        var orderedIgnore = Documentation(
            "mutation add(steps: List<NewStep>) { insert Step s from row in steps matched by s.label { s.label = row.label } else discard returning s order by row }"
        );

        var unordered = Documentation(
            "mutation add(steps: List<NewStep>) { insert Step s from row in steps { s.label = row.label } returning s }"
        );

        await Assert.That(ordered).EndsWith("The rows follow the order of the list.</summary>");

        await Assert
            .That(orderedIgnore)
            .EndsWith(
                "The rows follow the order of the list; ignored items do not come back.</summary>"
            );

        await Assert
            .That(unordered)
            .EndsWith(
                "The order of the rows is not guaranteed. Return the key to match them with the items.</summary>"
            );
    }

    private static string CodeOf(string diagnostic) => diagnostic.Split(' ', 2)[0];

    private static string Documentation(string unit)
    {
        var lines = Filled.Generated(Schema, unit).Split('\n').Select(x => x.Trim()).ToList();
        var method = lines.FindIndex(x => x.StartsWith("public async ", StringComparison.Ordinal));

        return lines[method - 1].StartsWith("///", StringComparison.Ordinal)
            ? lines[method - 1]
            : string.Empty;
    }
}
