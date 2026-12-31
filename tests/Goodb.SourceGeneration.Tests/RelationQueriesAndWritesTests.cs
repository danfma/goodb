using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 086 (Part 3): entity key parameters, key comparisons and projections, backlinks over alternate keys,
/// records holding single/alternate keys, writing by key or by parts, <c>with</c> bindings, and diagnostics
/// <c>ORM633</c>–<c>ORM637</c>.
/// </summary>
public sealed class RelationQueriesAndWritesTests
{
    private const string Schema = """
        module app

        entity Student {
          id: Uuid @primary
          name: String
        }

        entity Room {
          id: Uuid @primary
          tenant_id: Uuid
          code: String
          global_code: String @unique
          name: String
          bookings: Set<Booking>(owner: room)

          rules {
            unique(tenant_id, code)
          }
        }

        entity Seat {
          row: Int
          col: Int
          label: String

          rules {
            primary(row, col)
          }
        }

        entity KeylessRoom {
          code: String @unique
          name: String
          notes: Set<KeylessNote>
        }

        entity KeylessNote {
          id: Int @primary
          room: KeylessRoom? by (code)
        }

        entity Booking {
          id: Uuid @primary
          tenant_id: Uuid
          student: Student
          room: Room by (tenant_id shared, code)
          optional_room: Room? by (tenant_id shared, code)
          seat: Seat?
        }

        entity Stay {
          id: Int @primary
          room_code: String
          room: Room by (global_code shared with room_code)
        }

        entity OptionalPairOwner {
          id: Int @primary
          tenant_id: Uuid?
          code: String?
          room: Room? by (tenant_id shared, code shared)
        }

        record BookingInput {
          id: Uuid
          tenant_id: Uuid
          student: Student
          room: Room by (tenant_id, code)
          optional_room: Room? by (tenant_id, code)
        }

        """;

    private const string GuardedTenant = "optional_room_code\" IS NOT NULL THEN ";

    [Test]
    public async Task Path_read_of_key_parts_emits_no_join_while_non_key_member_joins_on_every_key_column()
    {
        const string Units = """
            stream query key_parts_only() {
              from b in Booking
              order by b.id
              select {
                student_id = b.student.id
                room_tenant = b.room.tenant_id
                room_code = b.room.code
              }
            }

            stream query non_key_members() {
              from b in Booking
              order by b.id
              select {
                student_name = b.student.name
                room_name = b.room.name
              }
            }
            """;

        var result = Run(Schema + Units);

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(CompileErrors(Schema + Units)).IsEmpty();

        var generated = QueriesSource(result);

        var queries = generated[
            generated.IndexOf("_SqlPostgreSql :", StringComparison.Ordinal)..generated.IndexOf(
                "_SqlSqlite :",
                StringComparison.Ordinal
            )
        ];

        var noJoinEnd = queries.IndexOf("NonKeyMembersSql", StringComparison.Ordinal);
        var noJoinMethod = queries[..noJoinEnd];
        var joinMethod = queries[noJoinEnd..];

        await Assert.That(noJoinMethod).DoesNotContain("JOIN");
        await Assert.That(noJoinMethod).Contains("\"student_id\"");
        await Assert.That(noJoinMethod).Contains("\"tenant_id\"");
        await Assert.That(noJoinMethod).Contains("\"room_code\"");

        await Assert.That(joinMethod).Contains("JOIN \"app\".\"student\"");
        await Assert.That(joinMethod).Contains("JOIN \"app\".\"room\"");
        await Assert
            .That(joinMethod)
            .Contains("\"b\".\"tenant_id\" = \"room\".\"tenant_id\"")
            .And.Contains("\"b\".\"room_code\" = \"room\".\"code\"");
    }

    [Test]
    public async Task Entity_key_parameters_single_alternate_optional_nullable_reversed_keyless_and_cross_module_compile()
    {
        const string OtherModule = """
            module other

            entity Venue {
              id: Int @primary
              tenant_id: Int
              code: String

              rules {
                unique(tenant_id, code)
              }
            }
            """;

        const string AppUnits = """
            stream query by_student(student: Student) {
              from b in Booking
              where b.student == student
              select b
            }

            stream query by_room(room: Room by (tenant_id, code)) {
              from b in Booking
              where b.room == room
              select b
            }

            stream query by_room_reversed(room: Room by (code, tenant_id)) {
              from b in Booking
              where b.room == room
              select b
            }

            stream query by_optional_keys(
              student: optional Student,
              room: optional Room by (tenant_id, code)
            ) {
              from b in Booking
              where b.student == student when student
              where b.room == room when room
              select b
            }

            stream query by_keyless(room: KeylessRoom by (code)) {
              from n in KeylessNote
              where n.room == room
              select n
            }

            mutation set_optional_room(id: Uuid, room: Room? by (tenant_id, code)) {
              update Booking b where b.id == id set { b.optional_room = room }
            }

            mutation set_optional_keyless(id: Int, room: KeylessRoom? by (code)) {
              insert KeylessNote n { n.id = id; n.room = room }
            }

            stream query cross_module(venue: other.Venue by (tenant_id, code)) {
              from b in Booking
              select b
            }
            """;

        var files = new[]
        {
            new TestAdditionalText("schema/other.goql", OtherModule),
            new TestAdditionalText("schema/app.goql", Schema + AppUnits),
        };

        var result = GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(GeneratedCodeCompilation.Errors(files, string.Empty)).IsEmpty();

        var queries = QueriesSource(result);
        var commands = CommandsSource(result);

        await Assert.That(queries).Contains("ByStudent(StudentKey student");
        await Assert.That(queries).Contains("ByRoom(RoomByTenantIdAndCode room");
        await Assert.That(queries).Contains("ByRoomReversed(RoomByTenantIdAndCode room");
        await Assert
            .That(queries)
            .Contains(
                "ByOptionalKeys(StudentKey? student = default, RoomByTenantIdAndCode? room = default"
            );
        await Assert.That(queries).Contains("ByKeyless(KeylessRoomByCode room");
        await Assert
            .That(queries)
            .Contains("CrossModule(global::Schema.Other.VenueByTenantIdAndCode venue");
        await Assert
            .That(commands)
            .Contains("SetOptionalRoom(global::System.Guid id, RoomByTenantIdAndCode? room");
        await Assert.That(commands).Contains("SetOptionalKeyless(int id, KeylessRoomByCode? room");
    }

    [Test]
    [Arguments("query q(room: Room by (tenant_id shared, code)) { from b in Booking select b }")]
    [Arguments(
        "query q(room: Room by (tenant_id shared with tenant_id, code)) { from b in Booking select b }"
    )]
    [Arguments("query q(room: Room by code) { from b in Booking select b }")]
    [Arguments("query q(room: Room by ()) { from b in Booking select b }")]
    [Arguments("query q(room: Room by (tenant_id, code)?) { from b in Booking select b }")]
    [Arguments("query q(x: Int by (id)) { from b in Booking select b }")]
    [Arguments("query q(xs: List<Room> by (code)) { from b in Booking select b }")]
    [Arguments("query q(r: BookingInput by (id)) { from b in Booking select b }")]
    [Arguments("query q(k: KeylessRoom) { from b in Booking select b }")]
    [Arguments("query q(room: Room by (name)) { from b in Booking select b }")]
    [Arguments("record BadRecord { room: Room by (tenant_id shared, code) }")]
    public async Task Invalid_key_parameter_or_record_by_clause_reports_ORM633(string declaration)
    {
        var result = Run(Schema + declaration);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM633");
    }

    [Test]
    public async Task Key_comparisons_and_null_tests_generate_expected_sql_and_compile()
    {
        const string Units = """
            stream query room_checks(student: Student, room: Room by (tenant_id, code)) {
              from b in Booking
              where b.student == student
              where b.room == room
              where b.optional_room is not null && b.room != b.optional_room
              select b
            }

            stream query missing_optional_room() {
              from b in Booking
              where b.optional_room is null
              select b
            }

            stream query all_shared_null_checks(id: Int) {
              from o in OptionalPairOwner
              where o.id == id && (o.room is null || o.room is not null)
              select o
            }
            """;

        var result = Run(Schema + Units);

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(CompileErrors(Schema + Units)).IsEmpty();

        var queries = QueriesSource(result);

        await Assert
            .That(queries)
            .Contains("(\"tenant_id\" IS NULL OR \"code\" IS NULL)")
            .And.Contains("(\"tenant_id\" IS NOT NULL AND \"code\" IS NOT NULL)");
    }

    [Test]
    public async Task Only_shared_parts_of_an_optional_reference_are_guarded()
    {
        const string OwnParts = """
            stream query by_seat(seat: Seat) {
              from b in Booking
              where b.seat == seat
              select b
            }

            stream query by_seat_col(col: Int) {
              from b in Booking
              where b.seat.col == col
              select b
            }
            """;

        const string SharedPart = """
            stream query by_optional_room(room: Room by (tenant_id, code)) {
              from b in Booking
              where !(b.optional_room == room)
              select b
            }
            """;

        var ownParts = Run(Schema + OwnParts);
        var sharedPart = Run(Schema + SharedPart);

        await Assert.That(ErrorsOf(ownParts)).IsEmpty();
        await Assert.That(ErrorsOf(sharedPart)).IsEmpty();

        await Assert
            .That(QueriesSource(ownParts))
            .Contains("\"seat_row\" = $1 AND \"seat_col\" = $2")
            .And.DoesNotContain("CASE");

        await Assert.That(QueriesSource(sharedPart)).Contains(GuardedTenant);
    }

    // The own part is compared too, so a row without the reference is left out, and the bare column uses its index (#117).
    [Test]
    [Arguments("where b.optional_room == room")]
    [Arguments("where (b.optional_room == room) && b.id == id")]
    [Arguments("where b.optional_room.tenant_id == tenant && b.optional_room.code == code")]
    [Arguments("where b.optional_room.tenant_id == tenant\n  where b.optional_room.code == code")]
    [Arguments(
        "where b.room.code == code when code\n  where b.optional_room == room",
        "optional String"
    )]
    public async Task A_shared_part_is_bare_where_the_own_parts_have_to_be_equal(
        string filter,
        string codeType = "String"
    )
    {
        var result = Run(Schema + UnitWith(filter, codeType));

        await Assert.That(ErrorsOf(result)).IsEmpty();

        await Assert
            .That(Unescaped(QueriesSource(result)))
            .Contains("\"optional_room_code\" = ")
            .And.DoesNotContain(GuardedTenant);
    }

    [Test]
    [Arguments("where !(b.optional_room == room)")]
    [Arguments("where b.optional_room == room || b.id == id")]
    [Arguments("where b.optional_room != room")]
    [Arguments("where b.optional_room.tenant_id == tenant")]
    [Arguments("where b.optional_room.tenant_id == tenant && b.optional_room.code != code")]
    [Arguments("where b.optional_room.tenant_id == tenant && !(b.optional_room.code == code)")]
    [Arguments("where b.optional_room.tenant_id == tenant && b.room.code == code")]
    [Arguments(
        "let n = b.room.code + code; where b.optional_room.tenant_id == tenant\n  where b.optional_room.code == n && n != code"
    )]
    [Arguments(
        "let n = b.room.code + code; join r in Room on r.code == n\n  where b.optional_room.tenant_id == tenant\n  where b.optional_room.code == r.code && n != code"
    )]
    [Arguments(
        "where b.optional_room.tenant_id == tenant\n  where b.optional_room.code == code when code",
        "optional String"
    )]
    public async Task A_shared_part_is_guarded_where_an_own_part_may_be_missing(
        string filter,
        string codeType = "String"
    )
    {
        var result = Run(Schema + UnitWith(filter, codeType));

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(Unescaped(QueriesSource(result))).Contains(GuardedTenant);
    }

    [Test]
    public async Task A_shared_part_is_bare_in_a_when_that_compares_the_own_parts()
    {
        const string Unit = """
            stream query q(room: optional Room by (tenant_id, code)) {
              from b in Booking
              where b.optional_room == room when room
              select b
            }
            """;

        var result = Run(Schema + Unit);

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert
            .That(Unescaped(QueriesSource(result)))
            .Contains("\"tenant_id\" = ")
            .And.Contains("\"optional_room_code\" = ")
            .And.DoesNotContain("CASE WHEN");
    }

    [Test]
    [Arguments("update Booking b where b.optional_room == room set { b.optional_room = null }")]
    [Arguments("delete Booking b where b.optional_room == room")]
    [Arguments("delete Booking b where b.optional_room == room && b.student.name == \"A\"")]
    [Arguments("delete Booking b where (b.optional_room == room && b.student.name == \"A\")")]
    public async Task A_shared_part_is_bare_in_the_filter_of_a_write(string command)
    {
        var result = Run(
            Schema + "mutation m(room: Room by (tenant_id, code)) { " + command + " }"
        );

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert
            .That(CommandsSource(result))
            .Contains("\"tenant_id\" = $1 AND ")
            .And.Contains("\"optional_room_code\" = $2")
            .And.DoesNotContain("CASE WHEN");
    }

    // The schema is refused, and a unit that reads such a key stopped the generator before it could say so.
    [Test]
    [Arguments("Ticket")]
    [Arguments("Pair")]
    public async Task A_reference_marked_as_the_primary_key_reports_ORM036_beside_a_unit_that_reads_it(
        string target
    )
    {
        var result = Run(
            $$"""
            module app

            entity Ticket { id: Int @primary }
            entity Pair { a: Int; b: Int; rules { primary(a, b) } }
            entity Member { id: {{target}} @primary; boss: Member? }

            stream query q() { from m in Member where m.boss.id is null select { boss = m.boss.id } }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains("ORM036");
    }

    [Test]
    [Arguments("query q(id: Uuid) { from b in Booking where b.student == id select b }", "ORM634")]
    [Arguments("query q() { from n in KeylessNote where n.room == \"A\" select n }", "ORM634")]
    [Arguments(
        "query q(ids: List<Uuid>) { from b in Booking where b.student in ids select b }",
        "ORM634"
    )]
    [Arguments(
        "mutation m(id: Uuid) { with s = (insert Student x { x.id = id; x.name = \"A\" }); delete Student x where x.id == s }",
        "ORM634"
    )]
    [Arguments("query q(room: Room) { from b in Booking where b.room == room select b }", "ORM635")]
    [Arguments(
        "query q(student: Student) { from b in Booking where b.room == student select b }",
        "ORM635"
    )]
    [Arguments(
        "query q(room: Room by (global_code)) { from b in Booking where b.room == room select b }",
        "ORM635"
    )]
    public async Task Invalid_key_comparisons_report_ORM634_or_ORM635(
        string unit,
        string expectedId
    )
    {
        var result = Run(Schema + unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains(expectedId);
    }

    [Test]
    public async Task Reference_key_projections_and_backlink_collections_compile_cleanly()
    {
        const string Units = """
            stream query booking_keys_shape() {
              from b in Booking
              order by b.id
              select b {
                id
                student
                room
                optional_room
              }
            }

            stream query booking_keys_anonymous() {
              from b in Booking
              order by b.id
              select {
                b.id
                b.student
                b.room
                b.optional_room
              }
            }

            stream query rooms_with_bookings() {
              from r in Room
              order by r.id
              select r {
                id
                code
                bookings: {
                  id
                  student
                  room
                }
              }
            }

            stream query keyless_rooms_with_notes() {
              from r in KeylessRoom
              order by r.code
              select r {
                code
                name
                notes: {
                  id
                  room
                }
              }
            }

            stream query all_shared_key_projection() {
              from o in OptionalPairOwner
              order by o.id
              select o {
                id
                room
              }
            }
            """;

        var result = Run(Schema + Units);

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(CompileErrors(Schema + Units)).IsEmpty();

        var queries = QueriesSource(result);

        await Assert.That(queries).Contains("StudentKey Student");
        await Assert.That(queries).Contains("RoomByTenantIdAndCode Room");
        await Assert.That(queries).Contains("RoomByTenantIdAndCode? OptionalRoom");

        // Backlink on Room correlates on BOTH tenant_id and code; backlink on KeylessRoom correlates on code.
        await Assert
            .That(queries)
            .Contains("\"bookings\".\"tenant_id\" = \"r\".\"tenant_id\"")
            .And.Contains("\"bookings\".\"room_code\" = \"r\".\"code\"");

        await Assert.That(queries).Contains("\"notes\".\"room_code\" = \"r\".\"code\"");
    }

    [Test]
    public async Task Writing_by_key_by_parts_by_record_and_by_with_binding_compiles_with_shared_part_checks()
    {
        const string Units = """
            mutation write_by_key(
              id: Uuid,
              tenant_id: Uuid,
              student: Student,
              room: Room by (tenant_id, code),
              optional_room: Room? by (tenant_id, code)
            ) {
              insert Booking b {
                b.id = id
                b.tenant_id = tenant_id
                b.student = student
                b.room = room
                b.optional_room = optional_room
              }
            }

            mutation update_by_key(id: Uuid, room: Room by (tenant_id, code)) {
              update Booking b where b.id == id set {
                b.room = room
                b.optional_room = b.room
              }
            }

            mutation clear_optional(id: Uuid) {
              update Booking b where b.id == id set {
                b.optional_room = null
              }
            }

            mutation write_by_parts(
              id: Uuid,
              tenant_id: Uuid,
              student_id: Uuid,
              code: String,
              seat_row: Int,
              seat_col: Int
            ) {
              insert Booking b {
                b.id = id
                b.tenant_id = tenant_id
                b.student.id = student_id
                b.room.code = code
                b.seat.row = seat_row
                b.seat.col = seat_col
              }
            }

            mutation update_by_parts(id: Uuid, code: String, seat_row: Int, seat_col: Int) {
              update Booking b where b.id == id set {
                b.room.code = code
                b.seat.row = seat_row
                b.seat.col = seat_col
              }
            }

            mutation write_from_record(rows: List<BookingInput>) {
              insert Booking b from row in rows {
                b.id = row.id
                b.tenant_id = row.tenant_id
                b.student = row.student
                b.room = row.room
                b.optional_room = row.optional_room
              }
            }

            mutation write_from_with_bindings(
              sid: Uuid,
              rid: Uuid,
              bid: Uuid,
              tenant_id: Uuid,
              code: String,
              global_code: String
            ) {
              atomic {
                with s = (insert Student x { x.id = sid; x.name = "Ana" })
                with rcode = (insert Room x {
                  x.id = rid
                  x.tenant_id = tenant_id
                  x.code = code
                  x.global_code = global_code
                  x.name = "Lab"
                } returning x.code)
                insert Booking b {
                  b.id = bid
                  b.tenant_id = tenant_id
                  b.student = s
                  b.room.code = rcode
                }
              }
            }
            """;

        var result = Run(Schema + Units);

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(CompileErrors(Schema + Units)).IsEmpty();

        var commands = CommandsSource(result);

        // Insert checks room.TenantId against tenant_id in C#; update checks in SQL with goodb-shared-part sentinel.
        await Assert.That(commands).Contains("SharedPartMismatchException");
        await Assert.That(commands).Contains("goodb-shared-part|app.Booking|room|tenant_id|");
    }

    [Test]
    [Arguments(
        "mutation m(id: Int, rc: String, r: Room by (global_code)) { insert Stay s { s.id = id; s.room_code = rc; s.room = r } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid, t: Uuid, c: String) { update Booking b where b.id == id set { b.room.tenant_id = t; b.room.code = c } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid, r: Int) { update Booking b where b.id == id set { b.seat.row = r } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid, room: Room by (tenant_id, code), c: String) { update Booking b where b.id == id set { b.room = room; b.room.code = c } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid, c: String) { update Booking b where b.id == id set { b.room.missing = c } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Booking b where b.id == id set { b.id.x = id } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Booking b where b.id == id set { b.seat.row += 1; b.seat.col = 1 } }",
        "ORM636"
    )]
    [Arguments(
        "mutation m(id: Uuid, rid: Uuid, t: Uuid, c: String, g: String) { with r = (insert Room x { x.id = rid; x.tenant_id = t; x.code = c; x.global_code = g; x.name = \"A\" }); update Booking b where b.id == id set { b.room = r } }",
        "ORM637"
    )]
    [Arguments(
        "mutation m(id: Uuid, s: Uuid) { update Booking b where b.id == id set { b.student = s } }",
        "ORM635"
    )]
    [Arguments(
        "mutation m(id: Uuid, room: Room) { update Booking b where b.id == id set { b.room = room } }",
        "ORM635"
    )]
    public async Task Invalid_reference_assignments_report_ORM635_ORM636_or_ORM637(
        string mutation,
        string expectedId
    )
    {
        var result = Run(Schema + mutation);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).Contains(expectedId);
    }

    [Test]
    public async Task Part_assignment_with_computed_expression_using_parameter_named_like_reference_succeeds()
    {
        const string Unit = """
            mutation trim_room_code(id: Uuid, room: String) {
              update Booking b
              where b.id == id
              set { b.room.code = room.Trim() }
            }
            """;

        var result = Run(Schema + Unit);

        await Assert.That(ErrorsOf(result)).IsEmpty();
        await Assert.That(CompileErrors(Schema + Unit)).IsEmpty();
    }

    [Test]
    public async Task Assigning_with_binding_to_all_shared_reference_reports_only_ORM636()
    {
        const string Unit = """
            mutation write_all_shared(id: Int, rid: Uuid, t: Uuid, c: String, g: String) {
              with r = (insert Room x {
                x.id = rid
                x.tenant_id = t
                x.code = c
                x.global_code = g
                x.name = "A"
              })
              insert Stay s {
                s.id = id
                s.room_code = g
                s.room = r
              }
            }
            """;

        var result = Run(Schema + Unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ErrorsOf(result).Select(x => x.Id)).IsEquivalentTo(["ORM636"]);
    }

    [Test]
    public async Task Nested_key_part_assignment_enforces_leaf_size_and_one_of_constraints()
    {
        const string NestedSchema = """
            module app

            entity A {
              code: String(4) @primary @one_of("OK", "YES")
            }

            entity B {
              a: A
              seq: Int

              rules {
                primary(a, seq)
              }
            }

            entity C {
              id: Int @primary
              b: B
            }

            mutation too_long(id: Int) {
              insert C c { c.id = id; c.b.a.code = "TOO_LONG"; c.b.seq = 1 }
            }

            mutation unlisted(id: Int) {
              insert C c { c.id = id; c.b.a.code = "NOPE"; c.b.seq = 1 }
            }
            """;

        var result = Run(NestedSchema);
        var ids = ErrorsOf(result).Select(x => x.Id).ToList();

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(ids).Contains("ORM570").And.Contains("ORM425");
    }

    private static GeneratorDriverRunResult Run(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static IReadOnlyList<Diagnostic> ErrorsOf(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)];

    private static IReadOnlyList<Diagnostic> CompileErrors(string source) =>
        GeneratedCodeCompilation.Errors(source, string.Empty);

    private static string QueriesSource(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result
                .GeneratedTrees.Where(x =>
                    x.FilePath.Contains("Queries", StringComparison.OrdinalIgnoreCase)
                )
                .Select(x => x.ToString())
        );

    private static string CommandsSource(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result
                .GeneratedTrees.Where(x =>
                    x.FilePath.Contains("Commands", StringComparison.OrdinalIgnoreCase)
                )
                .Select(x => x.ToString())
        );

    // The SQL of a unit with a 'when' is in ordinary literals, and any other in raw ones.
    private static string Unescaped(string source) => source.Replace("\\\"", "\"");

    // Every name that a filter of the tests reads; one that is not read is not an error.
    private static string UnitWith(string filter, string codeType) =>
        $$"""
            stream query q(
              room: Room by (tenant_id, code),
              tenant: Uuid,
              id: Uuid,
              code: {{codeType}}
            ) {
              from b in Booking
              {{filter}}
              select b
            }
            """;
}
