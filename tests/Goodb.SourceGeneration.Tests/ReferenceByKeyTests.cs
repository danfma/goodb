using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 086 (Part 1): reference keys via <c>by (…)</c>, <c>shared</c> / <c>shared with</c>, every part shared
/// (including primary-key shared member), <c>@when_deleted(restrict)</c>, diagnostics <c>ORM628</c>–<c>ORM631</c> and
/// <c>ORM105</c>, and DDL on PostgreSQL and SQLite.
/// </summary>
public sealed class ReferenceByKeyTests
{
    private static readonly string[] SqliteAlone = ["Goodb.Provider.Sqlite"];

    private const string Rooms = """
        entity Room {
          id: Uuid @primary
          tenant_id: Uuid
          code: String
          name: String
          global_code: String @unique

          rules {
            unique(tenant_id, code)
          }
        }

        entity Keyless {
          code: String @unique
        }
        """;

    [Test]
    public async Task By_unique_single_and_composite_emit_expected_DDL_on_both_databases()
    {
        const string schema = """
            module app

            entity Room {
              id: Uuid @primary
              tenant_id: Uuid
              code: String
              name: String
              global_code: String @unique

              rules {
                unique(tenant_id, code)
              }
            }

            entity Student {
              id: Uuid @primary
              tenant_id: Uuid

              rules {
                unique(tenant_id, id)
              }
            }

            entity Booking {
              id: Uuid @primary
              tenant_id: Uuid
              org_id: Uuid
              student: Student by (tenant_id shared, id) @when_deleted(delete)
              room: Room by (tenant_id shared, code)
              reversed: Room by (code, tenant_id shared)
              aliased: Room by (tenant_id shared with org_id, code)
              optional_room: Room? by (tenant_id shared, code)
              direct: Room by (global_code) @column("direct_code")
              restricted: Room by (global_code) @when_deleted(restrict)
            }
            """;

        var result = Run(schema);
        var sources = AllSources(result);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"student_id\") REFERENCES \"app\".\"student\" (\"tenant_id\", \"id\") ON DELETE CASCADE"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"room_code\") REFERENCES \"app\".\"room\" (\"tenant_id\", \"code\")"
            );

        // Order follows the target constraint (tenant_id, code) even when written reversed.
        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"reversed_code\") REFERENCES \"app\".\"room\" (\"tenant_id\", \"code\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"org_id\", \"aliased_code\") REFERENCES \"app\".\"room\" (\"tenant_id\", \"code\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"optional_room_code\") REFERENCES \"app\".\"room\" (\"tenant_id\", \"code\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"direct_code\") REFERENCES \"app\".\"room\" (\"global_code\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"restricted_global_code\") REFERENCES \"app\".\"room\" (\"global_code\") ON DELETE RESTRICT"
            );

        // SQLite DDL also emits ON DELETE RESTRICT and unique-target foreign keys.
        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"restricted_global_code\") REFERENCES \"app.room\" (\"global_code\") ON DELETE RESTRICT"
            );
    }

    [Test]
    public async Task Keyless_target_referenced_by_unique_is_accepted_and_plain_ref_stays_ORM166()
    {
        var ok = Run(
            "module app\n" + Rooms + "\nentity Ref { id: Int @primary; k: Keyless by (code) }"
        );

        var bad = Run("module app\n" + Rooms + "\nentity Ref { id: Int @primary; k: Keyless }");

        await Assert.That(ErrorsOf(ok)).IsEmpty();
        await Assert.That(ErrorsOf(bad).Select(x => x.Id)).IsEquivalentTo(["ORM166"]);
    }

    [Test]
    public async Task Every_part_shared_required_optional_and_primary_key_member_emit_clean_DDL()
    {
        const string schema = """
            module app

            entity Parent {
              tenant_id: Uuid
              id: Uuid

              rules {
                primary(tenant_id, id)
              }
            }

            entity Child {
              parent_id: Uuid @primary
              tenant_id: Uuid
              parent: Parent by (tenant_id shared, id shared with parent_id) @when_deleted(delete)
            }

            entity Room {
              id: Uuid @primary
              code: String @unique
            }

            entity Stay {
              id: Uuid @primary
              room_code: String
              room: Room by (code shared with room_code) @when_deleted(restrict)
              backup_code: String?
              backup: Room? by (code shared with backup_code) @when_deleted(null)
            }
            """;

        var result = Run(schema);
        var sources = AllSources(result);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        // Section 5 primary-key shared member example on both PostgreSQL and SQLite.
        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"parent_id\") REFERENCES \"app\".\"parent\" (\"tenant_id\", \"id\") ON DELETE CASCADE"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"parent_id\") REFERENCES \"app.parent\" (\"tenant_id\", \"id\") ON DELETE CASCADE"
            );

        // Required all-shared with restrict, and optional all-shared with plain SET NULL (no ORM597).
        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"room_code\") REFERENCES \"app\".\"room\" (\"code\") ON DELETE RESTRICT"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"backup_code\") REFERENCES \"app\".\"room\" (\"code\") ON DELETE SET NULL"
            );

        await Assert.That(sources).DoesNotContain("ON DELETE SET NULL (\"backup_code\")");

        // Zero-own-column references add no extra properties to the C# entity in Part 1.
        var childEntity = result
            .Results[0]
            .GeneratedSources.Single(x =>
                x.HintName.EndsWith("App.Child.g.cs", StringComparison.Ordinal)
            )
            .SourceText.ToString();

        await Assert.That(childEntity).Contains("ParentId");
        await Assert.That(childEntity).Contains("TenantId");
        await Assert.That(childEntity).DoesNotContain("ParentTenantId");
    }

    [Test]
    public async Task All_shared_with_required_and_optional_holders_requires_PostgreSql_for_when_deleted_null()
    {
        const string schema = """
            module app

            entity Room {
              id: Uuid @primary
              tenant_id: Uuid
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            entity Stay {
              id: Uuid @primary
              tenant_id: Uuid
              room_code: String?
              room: Room? by (tenant_id shared, code shared with room_code) @when_deleted(null)
            }
            """;

        var every = Run(schema);
        var pgOnly = Run(schema, database: "PostgreSql");

        await Assert.That(ErrorsOf(every).Select(x => x.Id)).IsEquivalentTo(["ORM597"]);
        await Assert.That(ErrorsOf(pgOnly)).IsEmpty();

        await Assert.That(AllSources(pgOnly)).Contains("ON DELETE SET NULL (\"room_code\")");
    }

    [Test]
    public async Task Contextual_by_shared_with_and_restrict_remain_free_as_member_names()
    {
        const string schema = """
            module app

            entity Room {
              id: Int @primary
              shared: String @unique
              by: Int
              with: String
              restrict: Bool
            }

            entity Booking {
              id: Int @primary
              by: String
              shared: Bool
              with: String
              restrict: Bool
              room: Room by (shared shared with with) @when_deleted(restrict)
            }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    [Arguments("room: Room by global_code;", "ORM628")]
    [Arguments("room: Room by ();", "ORM628")]
    [Arguments("room: Room by (global_code, global_code);", "ORM628")]
    [Arguments("room: Room by (global_code)?;", "ORM628")]
    [Arguments("label: String by (global_code);", "ORM628")]
    [Arguments("rooms: Set<Room> by (global_code);", "ORM628")]
    [Arguments("room: Room by (global_code with code);", "ORM628")]
    [Arguments("room: Room by (global_code shared with);", "ORM628")]
    [Arguments("room_code: String?; room: Room by (global_code shared with room_code);", "ORM630")]
    [Arguments("room_code: String; room: Room? by (global_code shared with room_code);", "ORM630")]
    [Arguments(
        "room_code: String; room: Room by (global_code shared with room_code) @column(\"rc\");",
        "ORM631"
    )]
    [Arguments("room: Room by (tenant_id, code) @column(\"rc\");", "ORM341")]
    [Arguments("tenant_id: Uuid; room: Room(tenant_id: tenant_id);", "ORM105")]
    public async Task Invalid_by_clause_or_all_shared_misuse_reports_expected_diagnostic(
        string members,
        string expected
    )
    {
        var schema =
            "module app\n"
            + Rooms
            + $"\nentity Booking {{ id: Uuid @primary; code: String; {members} }}";

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id).Distinct()).IsEquivalentTo([expected]);
    }

    [Test]
    [Arguments("code: String? @unique;", "code")]
    [Arguments("raw: Bytes @unique;", "raw")]
    [Arguments("doc: JsonText @unique;", "doc")]
    public async Task Unusable_target_key_part_reports_ORM629(string targetMember, string part)
    {
        var schema = $$"""
            module app

            entity Target {
              id: Int @primary
              {{targetMember}}
            }

            entity Owner {
              id: Int @primary
              target: Target by ({{part}})
            }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM629");
    }

    [Test]
    public async Task Partial_unique_with_where_is_refused_with_ORM352_and_explains_why()
    {
        const string schema = """
            module app

            entity Room {
              id: Uuid @primary
              tenant_id: Uuid
              code: String
              active: Bool

              rules {
                unique(tenant_id, code, where: active)
              }
            }

            entity Booking {
              id: Uuid @primary
              tenant_id: Uuid
              room: Room by (tenant_id shared, code)
            }
            """;

        var result = Run(schema);
        var errors = ErrorsOf(result);

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM352"]);

        await Assert
            .That(errors[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("partial 'unique' with 'where:'");
    }

    [Test]
    [Arguments(
        "entity B { id: Int @primary; code: String; rules { foreign; key (code); references; Room(code) } }"
    )]
    [Arguments("@foreign_key(code -> Room(code))\nentity B { id: Int @primary; code: String }")]
    public async Task Removed_foreign_key_syntax_reports_ORM105(string declaration)
    {
        var schema =
            "module app\nentity Room { id: Int @primary; code: String @unique }\n" + declaration;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM105");
    }

    [Test]
    public async Task Composite_primary_key_may_include_by_unique_reference_to_keyless_target()
    {
        var result = Run(
            """
            module app

            entity Room {
              code: String @unique
              name: String
            }

            entity Slot {
              room: Room by (code)
              seq: Int

              rules {
                primary(room, seq)
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();

        var sources = AllSources(result);

        await Assert.That(sources).Contains("PRIMARY KEY (\"room_code\", \"seq\")");

        await Assert
            .That(sources)
            .Contains("FOREIGN KEY (\"room_code\") REFERENCES \"app\".\"room\" (\"code\")");
    }

    [Test]
    public async Task Direct_assignment_to_all_shared_reference_is_refused_without_crashing()
    {
        var result = Run(
            """
            module app

            entity Room {
              id: Int @primary
              code: String @unique
            }

            entity Stay {
              id: Int @primary
              room_code: String
              room: Room by (code shared with room_code)
            }

            mutation writeStay(id: Int, rc: String, r: String) {
              insert Stay s {
                s.id = id
                s.room_code = rc
                s.room = r
              }
            }

            mutation updateStay(id: Int, r: String) {
              update Stay s where s.id == id set {
                s.room = r
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();

        var errors = ErrorsOf(result);

        await Assert.That(errors.Select(x => x.Id)).Contains("ORM636");

        await Assert
            .That(
                errors.Count(x =>
                    x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
                        .Contains("shares every part of its key")
                )
            )
            .IsEqualTo(2);
    }

    [Test]
    public async Task Broken_by_clause_on_keyless_target_does_not_crash_assignment_translator()
    {
        var result = Run(
            """
            module app

            entity Keyless {
              code: String
            }

            entity Booking {
              id: Int @primary
              room: Keyless by (missing)
            }

            mutation book(id: Int, r: String) {
              insert Booking b {
                b.id = id
                b.room = r
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM350");
    }

    [Test]
    public async Task Optional_by_unique_shape_join_to_keyless_target_generates_cleanly()
    {
        var result = Run(
            """
            module app

            entity Keyless {
              code: String @unique
              name: String
            }

            entity Booking {
              id: Int @primary
              k: Keyless? by (code)
            }

            stream query bookings_with_keyless() {
              from b in Booking
              order by b.id
              select b {
                id
                k: { name }
              }
            }

            entity Parent {
              id: Int @primary
              items: List<Item>(order: [id])
            }

            entity Item {
              id: Int @primary
              parent: Parent
              k: Keyless? by (code)
            }

            stream query parents_with_items() {
              from p in Parent
              order by p.id
              select p {
                id
                items: { k: { name } }
              }
            }

            query distinct_keyless_count() {
              from p in Parent
              select { c = count(from i in Item select distinct i { k: { name } }) }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    public async Task Multi_optional_all_shared_reference_guards_every_nullable_column()
    {
        var result = Run(
            """
            module app

            entity Target {
              a: Int
              b: Int
              name: String

              rules {
                primary(a, b)
              }
            }

            entity Owner {
              id: Int @primary
              a: Int?
              b: Int?
              t: Target? by (a shared, b shared)
            }

            stream query owner_t_a() {
              from o in Owner
              order by o.t
              select { a = o.t.a }
            }

            stream query owner_shapes() {
              from o in Owner
              order by o.id
              select distinct o {
                id
                t: { a; b }
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();

        var sources = AllSources(result);

        await Assert.That(sources).Contains("IS NOT NULL AND");
    }

    [Test]
    [Arguments("group")]
    [Arguments("session")]
    [Arguments("record")]
    [Arguments("entity")]
    public async Task Contextual_keyword_member_name_works_before_shared_in_by_clause(string member)
    {
        var result = Run(
            $$"""
            module app

            entity Target {
              {{member}}: Int
              code: String

              rules {
                unique({{member}}, code)
              }
            }

            entity Owner {
              id: Int @primary
              {{member}}: Int
              target: Target by ({{member}} shared, code)
              aliased: Target by ({{member}} shared with {{member}}, code)
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    public async Task Indirect_shared_required_column_through_optional_reference_keeps_not_null_in_set_null()
    {
        const string schema = """
            module app

            entity A {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity B {
              a: A
              id: Int

              rules {
                primary(a, id)
              }
            }

            entity Owner {
              id: Int @primary
              tenant_id: Int
              my_a: A? by (tenant_id shared, id)
              b_id: Int?
              b: B? by (a shared with my_a, id shared with b_id) @when_deleted(null)
            }
            """;

        var pgResult = Run(schema, database: "postgresql");

        await Assert.That(pgResult.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(pgResult)).IsEmpty();

        var pgSources = AllSources(pgResult);

        await Assert.That(pgSources).Contains("ON DELETE SET NULL (\"my_a_id\", \"b_id\")");

        var bothResult = Run(schema);

        await Assert.That(ErrorsOf(bothResult).Select(x => x.Id)).Contains("ORM597");
    }

    [Test]
    public async Task Assigning_single_column_by_unique_on_composite_pk_target_succeeds()
    {
        var result = Run(
            """
            module app

            entity Room {
              tenant_id: Int
              id: Int
              code: String @unique

              rules {
                primary(tenant_id, id)
              }
            }

            entity Booking {
              id: Int @primary
              room: Room by (code)
            }

            mutation book(id: Int, code: String) {
              insert Booking b {
                b.id = id
                b.room.code = code
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(AllSources(result)).Contains("\"room_code\"");
    }

    [Test]
    public async Task Assigning_multi_column_alternate_key_is_refused_without_dropping_columns()
    {
        var result = Run(
            """
            module app

            entity Room {
              id: Int @primary
              tenant_id: Int
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            entity Booking {
              id: Int @primary
              room: Room by (tenant_id, code)
            }

            mutation book(id: Int, tenant_id: Int) {
              insert Booking b {
                b.id = id
                b.room = tenant_id
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM635");
    }

    [Test]
    public async Task Reference_with_all_columns_covered_by_shared_reference_omits_assignment_and_refuses_direct_write()
    {
        var validResult = Run(
            """
            module app

            entity Venue {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity Shift {
              tenant_id: Int
              venue: Venue by (tenant_id shared, id)

              rules {
                unique(tenant_id, venue)
              }
            }

            entity Owner {
              id: Int @primary
              tenant_id: Int
              venue: Venue by (tenant_id shared, id)
              shift: Shift by (tenant_id, venue shared) @foreign_key(name: "owner_shift")
            }

            mutation add_owner(id: Int, tenant_id: Int, venue: Venue) {
              insert Owner o {
                o.id = id
                o.tenant_id = tenant_id
                o.venue = venue
              }
            }
            """
        );

        await Assert.That(validResult.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(validResult)).IsEmpty();

        var directWriteResult = Run(
            """
            module app

            entity Venue {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity Shift {
              tenant_id: Int
              venue: Venue by (tenant_id shared, id)

              rules {
                unique(tenant_id, venue)
              }
            }

            entity Owner {
              id: Int @primary
              tenant_id: Int
              venue: Venue by (tenant_id shared, id)
              shift: Shift by (tenant_id, venue shared) @foreign_key(name: "owner_shift")
            }

            mutation add_owner(id: Int, tenant_id: Int, venue: Venue) {
              insert Owner o {
                o.id = id
                o.tenant_id = tenant_id
                o.venue = venue
                o.shift = venue
              }
            }
            """
        );

        await Assert.That(directWriteResult.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(directWriteResult).Select(x => x.Id)).Contains("ORM636");
    }

    [Test]
    public async Task Single_column_by_unique_on_composite_pk_target_validates_size_on_literal_assignment()
    {
        var result = Run(
            """
            module app

            entity Room {
              tenant_id: Int
              id: Int
              code: String(4) @unique

              rules {
                primary(tenant_id, id)
              }
            }

            entity Booking {
              id: Int @primary
              room: Room by (code)
            }

            mutation book(id: Int) {
              insert Booking b {
                b.id = id
                b.room.code = "TOO_LONG"
              }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM570");
    }

    [Test]
    public async Task Copying_reference_with_different_key_of_same_target_reports_error_without_crashing()
    {
        var result = Run(
            """
            module app

            entity Room {
              id: Int @primary
              tenant_id: Int
              code: String

              rules {
                unique(tenant_id, id)
                unique(tenant_id, code)
              }
            }

            entity Booking {
              id: Int @primary
              tenant_id: Int
              primary_room: Room by (tenant_id shared, id)
              alt_room: Room by (tenant_id shared, code)
            }

            mutation swap(id: Int) {
              update Booking b
              where b.id == id
              set { b.alt_room = b.primary_room }
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM635");
    }

    [Test]
    public async Task Single_dotted_part_without_unique_suggests_rules_unique_syntax()
    {
        var result = Run(
            """
            module app

            entity Enrollment {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity Sheet {
              id: Int @primary
              enrollment: Enrollment
            }

            entity Note {
              id: Int @primary
              sheet: Sheet by (enrollment.id)
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();

        var orm352 = ErrorsOf(result).Single(x => x.Id == "ORM352");
        var message = orm352.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("unique(enrollment.id)");
        await Assert.That(message).DoesNotContain("@unique on 'enrollment.id'");
    }

    [Test]
    [Arguments("order: Order(start: 1);", "ORM300", null)]
    [Arguments("order: Order(order: id desc);", "ORM300", null)]
    [Arguments("order: Order(tenant_id: 123);", "ORM105", "'Order(tenant_id: 123)'")]
    public async Task Non_identifier_parenthesized_options_on_to_one_reference_report_accurate_diagnostic(
        string declaration,
        string expectedId,
        string? expectedText
    )
    {
        var result = Run(
            $$"""
            module app

            entity Order {
              id: Int @primary
              tenant_id: Int
            }

            entity Item {
              id: Int @primary
              {{declaration}}
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();

        var errors = ErrorsOf(result);

        await Assert.That(errors.Select(x => x.Id)).Contains(expectedId);

        if (expectedText is not null)
        {
            await Assert
                .That(
                    errors.Any(x =>
                        x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
                            .Contains(expectedText)
                    )
                )
                .IsTrue();
        }
    }

    [Test]
    public async Task Missing_unique_with_composite_reference_and_overlapping_member_deduplicates_suggestion()
    {
        var result = Run(
            """
            module app

            entity Parent {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity Mid {
              id: Int @primary
              tenant_id: Int
              parent: Parent by (tenant_id shared, id)
              code: String
            }

            entity Child {
              id: Int @primary
              mid: Mid by (parent, tenant_id, code)
            }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();

        var orm352 = ErrorsOf(result).FirstOrDefault(x => x.Id == "ORM352");

        await Assert.That(orm352).IsNotNull();

        var message = orm352!.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("unique(parent, code)");
    }

    [Test]
    public async Task All_shared_set_null_with_repeated_optional_owner_column_deduplicates_column_list()
    {
        const string mixedSchema = """
            module app

            entity Target {
              tenant_id: Int
              a: String
              b: String

              rules {
                unique(tenant_id, a, b)
              }
            }

            entity Owner {
              id: Int @primary
              tenant_id: Int
              x: String?
              target: Target? by (tenant_id shared, a shared with x, b shared with x) @when_deleted(null)
            }
            """;

        var pgResult = Run(mixedSchema, database: "postgresql");

        await Assert.That(pgResult.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(pgResult)).IsEmpty();

        var pgSources = AllSources(pgResult);

        await Assert.That(pgSources).Contains("ON DELETE SET NULL (\"x\")");
        await Assert.That(pgSources).DoesNotContain("ON DELETE SET NULL (\"x\", \"x\")");

        const string allOptionalSchema = """
            module app

            entity Pair {
              a: String
              b: String

              rules {
                unique(a, b)
              }
            }

            entity Holder {
              id: Int @primary
              x: String?
              pair: Pair? by (a shared with x, b shared with x) @when_deleted(null)
            }
            """;

        var bothResult = Run(allOptionalSchema);

        await Assert.That(bothResult.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(bothResult)).IsEmpty();
        await Assert.That(AllSources(bothResult)).Contains("ON DELETE SET NULL");
        await Assert.That(AllSources(bothResult)).DoesNotContain("ON DELETE SET NULL (");
    }

    private const string Bindings = """
        module app

        entity Room {
          id: Int @primary
          tenant_id: Int
          number: Int @unique

          rules {
            unique(tenant_id, number)
            unique(tenant_id, id)
          }
        }

        entity Suite {
          tenant_id: Int
          id: Int
          number: Int @unique

          rules {
            primary(tenant_id, id)
          }
        }

        entity Booking {
          id: Int @primary
          tenant_id: Int
          ext: Room? by (number)
          scoped: Room? by (tenant_id shared, number)
          suite: Suite? by (number)
          plain: Room?
          whole: Room? by (tenant_id shared, id)
          flip: Room? by (id, tenant_id shared)
          home: Suite?
        }

        """;

    private const string NewRoom =
        "insert Room x { x.id = id; x.tenant_id = tenant; x.number = number }";

    private const string NewSuite =
        "insert Suite x { x.id = id; x.tenant_id = tenant; x.number = number }";

    private static GeneratorDriverRunResult RunBound(string bound, string terminal) =>
        Run(
            Bindings
                + $"mutation book(id: Int, tenant: Int, number: Int) {{\n  with r = ({bound})\n  {terminal}\n}}"
        );

    [Test]
    [Arguments(
        NewRoom,
        "insert Booking k { k.id = id; k.tenant_id = tenant; k.ext = r }",
        "ORM637",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "insert Booking k { k.id = id; k.tenant_id = tenant; k.ext = (r) }",
        "ORM637",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "update Booking k where k.id == id set { k.ext = r }",
        "ORM637",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "update Booking k where k.id == id set { k.ext = tenant == 1 ? r : number }",
        "ORM637",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "insert Booking k matched by k.id { k.id = id; k.tenant_id = tenant } else update { k.ext = r }",
        "ORM637",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "insert Booking k { k.id = id; k.tenant_id = tenant; k.scoped = r }",
        "ORM637",
        "RoomByTenantIdAndNumber"
    )]
    [Arguments(
        NewSuite,
        "insert Booking k { k.id = id; k.tenant_id = tenant; k.suite = r }",
        "ORM637",
        "SuiteByNumber"
    )]
    [Arguments(
        "insert Room x { x.id = id; x.tenant_id = tenant; x.number = number } returning x.id",
        "update Booking k where k.id == id set { k.ext = r }",
        "ORM635",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "update Booking k matched by k.id == id { k.tenant_id = tenant; k.ext = r } else insert same",
        "ORM637",
        "RoomByNumber"
    )]
    public async Task The_primary_key_of_a_binding_is_not_assigned_to_a_reference_by_another_key(
        string bound,
        string terminal,
        string expectedId,
        string keyType
    )
    {
        var result = RunBound(bound, terminal);

        await Assert.That(result.Results[0].Exception).IsNull();

        var error = ErrorsOf(result).Single();
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(error.Id).IsEqualTo(expectedId);
        await Assert.That(message).Contains(keyType);
    }

    [Test]
    [Arguments(NewRoom, "delete Booking k where k.ext == r", "RoomByNumber")]
    [Arguments(NewRoom, "delete Booking k where r == k.ext", "RoomByNumber")]
    [Arguments(NewRoom, "delete Booking k where k.ext != r", "RoomByNumber")]
    [Arguments(NewRoom, "delete Booking k where r != k.ext", "RoomByNumber")]
    [Arguments(NewRoom, "delete Booking k where k.ext == (r)", "RoomByNumber")]
    [Arguments(
        NewRoom,
        "update Booking k where k.id == id && k.ext == r set { k.tenant_id = tenant }",
        "RoomByNumber"
    )]
    [Arguments(
        NewRoom,
        "insert Booking k matched by k.id { k.id = id; k.tenant_id = tenant } else update if k.ext != r { k.tenant_id = tenant }",
        "RoomByNumber"
    )]
    [Arguments(NewRoom, "delete Booking k where k.scoped == r", "RoomByTenantIdAndNumber")]
    [Arguments(NewSuite, "delete Booking k where k.suite == r", "SuiteByNumber")]
    public async Task The_primary_key_of_a_binding_is_not_compared_with_a_reference_by_another_key(
        string bound,
        string terminal,
        string keyType
    )
    {
        var result = RunBound(bound, terminal);

        await AssertKeyComparisonRefused(result, keyType);
    }

    [Test]
    [Arguments("delete Booking k where k.scoped == r", "RoomByTenantIdAndNumber")]
    [Arguments("delete Booking k where k.ext == r", "RoomByNumber")]
    public async Task Comparing_a_binding_with_an_alternate_key_reference_names_both_key_types(
        string terminal,
        string keyType
    )
    {
        var result = RunBound(NewRoom, terminal);

        await AssertKeyComparisonRefused(result, keyType);
    }

    [Test]
    [Arguments("delete Booking k where k.scoped == number", "k.scoped.number == number")]
    [Arguments("delete Booking k where number != k.scoped", "number != k.scoped.number")]
    public async Task A_value_compared_with_a_shared_reference_by_another_key_is_not_sent_to_the_primary_key(
        string terminal,
        string suggestion
    )
    {
        var result = Run(
            Bindings + $"mutation book(id: Int, tenant: Int, number: Int) {{\n  {terminal}\n}}"
        );

        var error = ErrorsOf(result).Single();
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(error.Id).IsEqualTo("ORM634");
        await Assert.That(message).Contains(suggestion);
        await Assert.That(message).DoesNotContain("k.scoped.id");
    }

    [Test]
    public async Task The_member_that_a_shared_reference_refers_by_is_compared_with_the_part_that_a_binding_returns()
    {
        var result = RunBound(
            "insert Room x { x.id = id; x.tenant_id = tenant; x.number = number } returning x.number",
            "delete Booking k where k.scoped.number == r"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    // The reference is the last of the path, which goes into the key that holds it.
    [Test]
    public async Task The_primary_key_of_a_binding_is_not_compared_with_a_reference_by_another_key_inside_a_key()
    {
        var result = Run(
            """
            module app
            entity Room { id: Int @primary; number: Int @unique }
            entity Slot { room: Room by (number); seq: Int; rules { primary(room, seq) } }
            entity Booking { id: Int @primary; slot: Slot }
            mutation book(id: Int, number: Int) {
              with r = (insert Room x { x.id = id; x.number = number })
              delete Booking b where b.slot.room == r
            }
            """
        );

        await AssertKeyComparisonRefused(result, "RoomByNumber");
    }

    [Test]
    [Arguments(NewRoom, "insert Booking k { k.id = id; k.tenant_id = tenant; k.whole = r }")]
    [Arguments(NewRoom, "insert Booking k { k.id = id; k.tenant_id = tenant; k.flip = r }")]
    [Arguments(NewRoom, "insert Booking k { k.id = id; k.tenant_id = tenant; k.plain = r }")]
    [Arguments(NewRoom, "delete Booking k where k.plain == r")]
    [Arguments(NewRoom, "delete Booking k where r != k.plain")]
    [Arguments(NewRoom, "delete Booking k where k.whole == r")]
    [Arguments(NewSuite, "insert Booking k { k.id = id; k.tenant_id = tenant; k.home = r }")]
    [Arguments(
        "insert Room x { x.id = id; x.tenant_id = tenant; x.number = number } returning x.number",
        "insert Booking k { k.id = id; k.tenant_id = tenant; k.ext.number = r }"
    )]
    [Arguments(
        "insert Room x { x.id = id; x.tenant_id = tenant; x.number = number } returning x.number",
        "update Booking k where k.id == id set { k.scoped.number = r }"
    )]
    [Arguments(
        "insert Room x { x.id = id; x.tenant_id = tenant; x.number = number } returning x.number",
        "delete Booking k where k.ext.number == r"
    )]
    public async Task A_binding_stays_accepted_where_it_holds_what_the_reference_refers_by(
        string bound,
        string terminal
    )
    {
        var result = RunBound(bound, terminal);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    [Arguments("insert Booking b { b.id = id; b.room.code = r }")]
    [Arguments("delete Booking b where b.room.code == r")]
    public async Task A_part_of_another_type_than_the_primary_key_is_taken_from_returning(
        string terminal
    )
    {
        const string schema = """
            module app

            entity Room {
              id: Uuid @primary
              code: String @unique
            }

            entity Booking {
              id: Int @primary
              room: Room? by (code)
            }

            """;

        var result = Run(
            schema
                + "mutation book(id: Int, room_id: Uuid, code: String) {\n"
                + "  with r = (insert Room x { x.id = room_id; x.code = code } returning x.code)\n"
                + $"  {terminal}\n}}"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    [Arguments("id: Int @primary; number: Int @unique;")]
    [Arguments("tenant_id: Int; id: Int; number: Int @unique; rules { primary(tenant_id, id); }")]
    public async Task A_record_member_accepts_by_alternate_key_and_refuses_shared(string room)
    {
        var ok = Run(
            $"module app\nentity Room {{ {room} }}\nrecord Item {{ e: Room by (number) }}\n"
        );

        await Assert.That(ok.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(ok)).IsEmpty();
        await Assert.That(AllSources(ok)).Contains("RoomByNumber E");

        var bad = Run(
            $"module app\nentity Room {{ {room} }}\nrecord Item {{ e: Room by (number shared) }}\n"
        );

        await Assert.That(bad.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(bad).Select(x => x.Id)).IsEquivalentTo(["ORM633"]);
    }

    private static async Task AssertKeyComparisonRefused(
        GeneratorDriverRunResult result,
        string keyType
    )
    {
        await Assert.That(result.Results[0].Exception).IsNull();

        var error = ErrorsOf(result).Single();
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(error.Id).IsEqualTo("ORM635");
        await Assert.That(message).Contains(keyType);
    }

    // 040: PostgreSQL takes one constraint of a name in a table, and these two keys derive one.
    [Test]
    [Arguments("a: Student by (id shared with n); b: Student by (serial shared with n)", null)]
    [Arguments(
        "a: Student by (id shared with n); b: Student by (serial shared with n)",
        "PostgreSql"
    )]
    [Arguments("a: Student by (id shared with n); b: Teacher by (id shared with n)", null)]
    [Arguments(
        "a: Student by (id shared with n); b: Teacher by (id shared with n) @foreign_key(name: \"booking_n_fkey\")",
        null
    )]
    public async Task Two_foreign_keys_over_the_same_columns_report_ORM032(
        string references,
        string? database
    )
    {
        var result = Run(OneColumnForTwoReferences(references), database);

        var error = ErrorsOf(result).Single();
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(error.Id).IsEqualTo("ORM032");
        await Assert.That(message).StartsWith("'booking_n_fkey' would name both ");
        await Assert.That(message).Contains("PostgreSQL");
        await Assert.That(message).Contains("@foreign_key(name:");
    }

    [Test]
    public async Task Two_foreign_keys_of_one_written_name_are_not_advised_to_write_one()
    {
        var result = Run(
            OneColumnForTwoReferences(
                "a: Student by (id shared with n) @foreign_key(name: \"x\"); b: Teacher by (id shared with n) @foreign_key(name: \"x\")"
            )
        );

        var error = ErrorsOf(result).Single();

        await Assert.That(error.Id).IsEqualTo("ORM032");

        await Assert
            .That(error.GetMessage(CultureInfo.InvariantCulture))
            .DoesNotContain("@foreign_key");
    }

    [Test]
    [Arguments("Goodb.Provider.PostgreSql")]
    [Arguments("Goodb.Provider.PostgreSql", "Goodb.Provider.Sqlite")]
    public async Task A_project_that_may_run_on_PostgreSQL_has_one_foreign_key_of_a_name(
        params string[] providers
    )
    {
        var result = Run(
            OneColumnForTwoReferences(
                "a: Student by (id shared with n); b: Teacher by (id shared with n)"
            ),
            providers: providers
        );

        await Assert.That(ErrorsOf(result).Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
    }

    [Test]
    public async Task A_project_of_SQLite_alone_keeps_two_foreign_keys_over_the_same_columns()
    {
        var result = Run(
            OneColumnForTwoReferences(
                "a: Student by (id shared with n); b: Teacher by (id shared with n)"
            ),
            providers: SqliteAlone
        );

        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    public async Task A_written_name_on_one_of_the_two_keys_corrects_it()
    {
        var result = Run(
            OneColumnForTwoReferences(
                "a: Student by (id shared with n); b: Teacher by (id shared with n) @foreign_key(name: \"booking_teacher\")"
            )
        );

        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    // One key written twice is as much a second constraint of its name, whatever the delete rules (091).
    [Test]
    [Arguments("a: Student by (id shared with n); b: Student by (id shared with n)", null)]
    [Arguments("a: Student by (id shared with n); b: Student by (id shared with n)", "PostgreSql")]
    [Arguments(
        "a: Student by (id shared with n) @when_deleted(delete); b: Student by (id shared with n)",
        null
    )]
    // A key to other things has the name already, and naming that one would correct nothing.
    [Arguments(
        "x: Teacher by (id shared with n); a: Student by (id shared with n); b: Student by (id shared with n)",
        null
    )]
    public async Task One_foreign_key_written_twice_reports_ORM032(
        string references,
        string? database
    )
    {
        var result = Run(OneColumnForTwoReferences(references), database);

        var messages = ErrorsOf(result)
            .Where(x => x.Id == "ORM032")
            .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            .ToList();

        await Assert
            .That(messages)
            .Contains(x =>
                x.StartsWith("'booking_n_fkey' would name ", StringComparison.Ordinal)
                && x.Contains("remove one of the two references, or give each its own columns")
                && !x.Contains("@foreign_key")
            );
    }

    // The two are told by their names, at the second one.
    [Test]
    [Arguments("a: Student by (id shared with n); b: Student by (serial shared with n)")]
    [Arguments("a: Student by (id shared with n); b: Teacher by (id shared with n)")]
    public async Task Two_foreign_keys_of_one_name_are_told_by_their_references(string references)
    {
        var schema = OneColumnForTwoReferences(references);

        var error = ErrorsOf(Run(schema)).Single();
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("'Booking.a'");
        await Assert.That(message).Contains("'Booking.b'");
        await Assert.That(message).Contains("name one of them with '@foreign_key(name:");
        await Assert.That(PlaceOf(error)).IsEqualTo(PlaceOfMember(schema, "b: "));
    }

    [Test]
    [Arguments(
        "n: Int; a: Student by (id shared with n); b: Student by (id shared with n)",
        "booking_n_fkey"
    )]
    // The order that each 'by (…)' has does not hide the pair.
    [Arguments(
        "t: Int; c: Int; a: Room by (tenant shared with t, code shared with c); b: Room by (code shared with c, tenant shared with t)",
        "booking_t_c_fkey"
    )]
    public async Task One_foreign_key_written_twice_is_told_by_its_references(
        string members,
        string name
    )
    {
        var schema = $$"""
            module app

            entity Student { id: Int @primary }
            entity Room { tenant: Int; code: Int; rules { primary(tenant, code) } }
            entity Booking { id: Int @primary; {{members}} }
            """;

        var error = ErrorsOf(Run(schema)).Single();
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(error.Id).IsEqualTo("ORM032");
        await Assert.That(message).StartsWith($"'{name}' would name ");
        await Assert.That(message).Contains("for 'a' and for 'b'");
        await Assert.That(message).Contains("remove one of the two references");
        await Assert.That(PlaceOf(error)).IsEqualTo(PlaceOfMember(schema, "b: "));
    }

    // A name on 'a' or on 'b' would be ORM625, so the one to name is the reference that has no twin.
    [Test]
    [Arguments("x: Teacher by (id shared with n); {0}; {1}", "a: ")]
    [Arguments("{0}; x: Teacher by (id shared with n); {1}", "x: ")]
    [Arguments("{0}; {1}; x: Teacher by (id shared with n)", "x: ")]
    public async Task A_reference_that_has_a_twin_is_not_advised_to_write_a_name(
        string references,
        string place
    )
    {
        var schema = OneColumnForTwoReferences(
            references
                .Replace("{0}", "a: Student by (id shared with n)")
                .Replace("{1}", "b: Student by (id shared with n)")
        );

        var errors = ErrorsOf(Run(schema));
        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM032", "ORM032"]);

        var naming = errors.Single(x => PlaceOf(x) == PlaceOfMember(schema, place));
        var twice = errors.Single(x => PlaceOf(x) == PlaceOfMember(schema, "b: "));

        await Assert
            .That(naming.GetMessage(CultureInfo.InvariantCulture))
            .Contains("name 'x' with '@foreign_key(name:");

        await Assert
            .That(twice.GetMessage(CultureInfo.InvariantCulture))
            .Contains("for 'a' and for 'b'");

        var named = schema.Replace(
            "x: Teacher by (id shared with n)",
            "x: Teacher by (id shared with n) @foreign_key(name: \"booking_teacher\")"
        );

        // What it says to write corrects it, and leaves the pair alone.
        await Assert
            .That(ErrorsOf(Run(named)).Select(PlaceOf))
            .IsEquivalentTo([PlaceOfMember(named, "b: ")]);
    }

    // The name on 'a' is ORM625 already, and one on 'b' would be too.
    [Test]
    public async Task A_twin_that_has_a_name_leaves_the_other_without_the_advice_to_write_one()
    {
        var result = Run(
            OneColumnForTwoReferences(
                "x: Teacher by (id shared with n); "
                    + "a: Student by (id shared with n) @foreign_key(name: \"k\"); "
                    + "b: Student by (id shared with n)"
            )
        );

        await Assert
            .That(
                ErrorsOf(result)
                    .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
                    .Any(x => x.Contains("name one of them"))
            )
            .IsFalse();
    }

    [Test]
    public async Task The_reference_to_name_is_told_to_take_another_name_when_it_has_one()
    {
        var schema = OneColumnForTwoReferences(
            "a: Student by (id shared with n); b: Student by (id shared with n); "
                + "x: Teacher by (id shared with n) @foreign_key(name: \"booking_n_fkey\")"
        );

        var error = ErrorsOf(Run(schema)).Single(x => PlaceOf(x) == PlaceOfMember(schema, "x: "));

        await Assert
            .That(error.GetMessage(CultureInfo.InvariantCulture))
            .Contains("give 'x' another name with '@foreign_key(name:");
    }

    // No name can be written on any of the four, so only the pairs are told.
    [Test]
    public async Task Two_pairs_over_the_same_columns_are_told_as_two_pairs()
    {
        var schema = OneColumnForTwoReferences(
            "x: Teacher by (id shared with n); y: Teacher by (id shared with n); "
                + "a: Student by (id shared with n); b: Student by (id shared with n)"
        );

        var errors = ErrorsOf(Run(schema));

        await Assert
            .That(errors.Select(PlaceOf))
            .IsEquivalentTo([PlaceOfMember(schema, "y: "), PlaceOfMember(schema, "b: ")]);

        await Assert
            .That(errors.Any(x => x.GetMessage(CultureInfo.InvariantCulture).Contains("@foreign")))
            .IsFalse();
    }

    [Test]
    public async Task Two_references_of_a_trait_are_told_where_the_trait_declares_the_second()
    {
        const string schema = """
            module app

            entity Student { id: Int @primary }
            trait Attended { n: Int; a: Student by (id shared with n); b: Student by (id shared with n) }
            entity Booking extending Attended { id: Int @primary }
            """;

        var error = ErrorsOf(Run(schema)).Single();

        await Assert.That(error.Id).IsEqualTo("ORM032");
        await Assert.That(PlaceOf(error)).IsEqualTo(PlaceOfMember(schema, "b: "));

        await Assert
            .That(error.GetMessage(CultureInfo.InvariantCulture))
            .Contains("the foreign key of 'Booking'");
    }

    [Test]
    public async Task A_project_of_SQLite_alone_keeps_one_foreign_key_written_twice()
    {
        var result = Run(
            OneColumnForTwoReferences(
                "a: Student by (id shared with n); b: Student by (id shared with n)"
            ),
            providers: SqliteAlone
        );

        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    [Test]
    public async Task Two_references_to_one_target_with_their_own_columns_build()
    {
        var result = Run(OneColumnForTwoReferences("a: Student; b: Student"));

        await Assert.That(ErrorsOf(result)).IsEmpty();
    }

    // The member written twice is what is wrong, and its key is not a second thing to correct.
    [Test]
    public async Task A_reference_declared_twice_is_not_told_as_one_foreign_key_twice()
    {
        var result = Run(
            OneColumnForTwoReferences(
                "a: Student by (id shared with n); a: Student by (id shared with n)"
            )
        );

        await Assert.That(ErrorsOf(result).Select(x => x.Id)).IsEquivalentTo(["ORM034"]);
    }

    // Columns (a, b) and a column a_b derive one name, and are not one set of columns.
    [Test]
    public async Task Foreign_keys_over_other_columns_of_one_name_are_told_as_two_things()
    {
        var result = Run(
            """
            module app
            entity P { a: Int; b: Int; rules { primary(a, b) } }
            entity Q { id: Int @primary }
            entity R { id: Int @primary; p: P; q: Q @column("p_a_p_b") }
            """
        );

        var errors = ErrorsOf(result);

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);

        await Assert
            .That(errors[0].GetMessage(CultureInfo.InvariantCulture))
            .DoesNotContain("PostgreSQL");
    }

    private static string OneColumnForTwoReferences(string references) =>
        $$"""
            module app

            entity Student { id: Int @primary; serial: Int @unique }
            entity Teacher { id: Int @primary }
            entity Booking { id: Int @primary; n: Int; {{references}} }
            """;

    private static GeneratorDriverRunResult Run(
        string schema,
        string? database = null,
        params string[] providers
    )
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (database is not null)
        {
            values["build_property.GoodbDatabase"] = database;
        }

        var driver = CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts: [new TestAdditionalText("schema/app.goql", schema)],
            optionsProvider: new Options(values)
        );

        var compilation = CSharpCompilation.Create(
            "Tests",
            references: providers.Select(x => CSharpCompilation.Create(x).ToMetadataReference())
        );

        return driver.RunGenerators(compilation).GetRunResult();
    }

    private static int PlaceOf(Diagnostic error) => error.Location.SourceSpan.Start;

    private static int PlaceOfMember(string schema, string member) =>
        schema.IndexOf($" {member}", StringComparison.Ordinal) + 1;

    private static IReadOnlyList<Diagnostic> ErrorsOf(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)];

    private static string AllSources(GeneratorDriverRunResult result) =>
        string.Join("\n", result.Results[0].GeneratedSources.Select(x => x.SourceText.ToString()));

    private sealed class Options(IReadOnlyDictionary<string, string> global)
        : AnalyzerConfigOptionsProvider
    {
        private readonly Map _global = new(global);

        public override AnalyzerConfigOptions GlobalOptions => _global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Map.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Map.Empty;

        private sealed class Map(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public static Map Empty { get; } =
                new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

            public override bool TryGetValue(string key, out string value) =>
                values.TryGetValue(key, out value!);
        }
    }
}
