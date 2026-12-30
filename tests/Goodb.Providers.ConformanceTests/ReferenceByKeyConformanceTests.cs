using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.ReferenceKeys;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 086 (Part 1): live PostgreSQL and SQLite proofs of <c>by (…)</c> references over unique keys,
/// <c>shared</c> / <c>shared with</c>, optional <c>Room? by (…)</c>, <c>@when_deleted(restrict)</c>, every part
/// shared (required, optional with <c>@when_deleted(null)</c>, and Section 5 primary-key shared <c>Child</c> with
/// <c>@when_deleted(delete)</c>) — proving both rows accepted and rows refused by the live databases.
/// </summary>
public sealed class ReferenceByKeyConformanceTests
{
    private static readonly JsonSerializerOptions CamelCaseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [Test]
    public async Task Every_part_shared_required_optional_restrict_and_primary_key_cascade_hold_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddRoom(1, 10, "A1", "G1", "Alpha");
            await session.AddRoom(2, 10, "B1", "G2", "Beta");

            // All-shared required (room_code -> Room.global_code) and optional (backup_code -> Room.global_code).
            await session.AddStay(1, "G1", "G2");
            await session.AddStay(2, "G1", null);

            // Unknown room_code is refused by the live database foreign key.
            var badRoomRefused = await RefusedAsync(async () =>
                await session.AddStay(3, "NOPE", null)
            );

            // Unknown backup_code is refused by the live database foreign key.
            var badBackupRefused = await RefusedAsync(async () =>
                await session.AddStay(4, "G1", "NOPE")
            );

            // @when_deleted(restrict) refuses deleting Room 1 while Stay 1 & 2 refer to G1.
            var restrictRefused = await RefusedAsync(async () => await session.RemoveRoom(1));

            // @when_deleted(null) on optional all-shared backup clears backup_code on both PostgreSQL and SQLite.
            await session.RemoveRoom(2);
            var staysAfterBackupDelete = await session.AllStays().ToListAsync();

            // Once referencing stays are removed, deleting Room 1 succeeds.
            await session.RemoveStay(1);
            await session.RemoveStay(2);
            var removedRoom1 = await session.RemoveRoom(1);

            // Section 5: primary-key member shared (Child.parent_id @primary + tenant_id -> Parent(tenant_id, id) ON DELETE CASCADE).
            await session.AddParent(10, 100, "P10");
            await session.AddParent(20, 200, "P20");
            await session.AddChild(100, 10, "ok-10");
            await session.AddChild(200, 20, "ok-20");

            // Cross-tenant child (tenant 10 pointing at parent 200 of tenant 20) is refused by the live FK.
            var crossTenantChildRefused = await RefusedAsync(async () =>
                await session.AddChild(200, 10, "wrong-tenant")
            );

            // Deleting Parent (10, 100) cascades and removes Child 100 while leaving Child 200 intact.
            await session.RemoveParent(10, 100);
            var childrenAfterDelete = await session.AllChildren().ToListAsync();

            return
            [
                $"badRoom:{badRoomRefused}",
                $"badBackup:{badBackupRefused}",
                $"restrict:{restrictRefused}",
                "stays:"
                    + string.Join(
                        ",",
                        staysAfterBackupDelete.Select(x =>
                            $"{x.Id}:{x.RoomCode}:{x.BackupCode ?? "-"}"
                        )
                    ),
                $"removedRoom1:{removedRoom1}",
                $"crossTenantChild:{crossTenantChildRefused}",
                "children:"
                    + string.Join(
                        ",",
                        childrenAfterDelete.Select(x => $"{x.ParentId}:{x.TenantId}:{x.Note}")
                    ),
            ];
        });

        string[] expected =
        [
            "badRoom:True",
            "badBackup:True",
            "restrict:True",
            "stays:1:G1:-,2:G1:-",
            "removedRoom1:1",
            "crossTenantChild:True",
            "children:200:20:ok-20",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Booking_unique_keys_shared_with_optional_and_restrict_accept_valid_and_refuse_invalid_rows_on_both_databases()
    {
        await using var pg = await ProviderHarness.CreateAsync("postgres");
        await using var sq = await ProviderHarness.CreateAsync("sqlite");

        await AssertBookingBehaviorAsync(
            pg.ConnectionString,
            isPostgres: true,
            roomTable: "reference_keys.room",
            bookingTable: "reference_keys.booking"
        );

        await AssertBookingBehaviorAsync(
            sq.ConnectionString,
            isPostgres: false,
            roomTable: "\"reference_keys.room\"",
            bookingTable: "\"reference_keys.booking\""
        );
    }

    [Test]
    public async Task Keyless_optional_join_and_multi_optional_all_shared_guards_hold_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddKeylessRoom("K1", "Keyless One");
            await session.AddKeylessNote(1, "K1");
            await session.AddKeylessNote(2, null);

            var notes = await session.KeylessNotes().ToListAsync();

            await session.AddRoom(1, 10, "A1", "G1", "Alpha");
            await session.AddOptionalPairOwner(1, 10, "A1");
            await session.AddOptionalPairOwner(2, 10, null);
            await session.AddOptionalPairOwner(3, null, "A1");
            await session.AddOptionalPairOwner(4, null, null);

            var pairs = await session.OptionalPairReads().ToListAsync();

            return
            [
                "notes:" + string.Join(",", notes.Select(x => $"{x.Id}:{x.Room?.Name ?? "-"}")),
                "pairs:"
                    + string.Join(
                        ",",
                        pairs.Select(x =>
                            $"{x.Id}:{x.RoomTenant?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}:"
                            + (x.Room is null ? "-" : $"{x.Room.TenantId}/{x.Room.Code}")
                        )
                    ),
            ];
        });

        string[] expected = ["notes:1:Keyless One,2:-", "pairs:1:10:10/A1,2:-:-,3:-:-,4:-:-"];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Typed_keys_load_by_GetAsync_materialize_on_entities_and_round_trip_through_json_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddRoom(1, 10, "A1", "G1", "Alpha");
            await session.AddRoom(2, 20, "B2", "G2", "Beta");
            await session.AddStay(1, "G1", "G2");
            await session.AddStay(2, "G1", null);
            await session.AddParent(10, 100, "P10");
            await session.AddChild(100, 10, "ok-10");
            await session.AddOptionalPairOwner(1, 10, "A1");
            await session.AddOptionalPairOwner(2, 10, null);
            await session.AddOptionalPairOwner(3, null, "A1");

            // Insert bookings directly via SQL (booking write parameters arrive in Part 3).
            var isPostgres = session.Dialect == DialectId.PostgreSql;
            var bookingTable = isPostgres ? "reference_keys.booking" : "\"reference_keys.booking\"";

            await ExecAsync(
                harness.ConnectionString,
                isPostgres,
                $"INSERT INTO {bookingTable} (id, tenant_id, org_id, room_code, aliased_room_code, optional_room_code, global_room_global_code) "
                    + "VALUES (1, 10, 20, 'A1', 'B2', NULL, 'G1'), (2, 10, 20, 'A1', 'B2', 'A1', 'G2')"
            );

            // GetAsync infers entity type from single-part and composite typed keys.
            Room? loadedRoom = await session.GetAsync(new RoomKey(1));
            Parent? loadedParent = await session.GetAsync(new ParentKey(10, 100));
            Child? loadedChild = await session.GetAsync(new ChildKey(100));
            Booking? b1 = await session.GetAsync(new BookingKey(1));
            Booking? b2 = await session.GetAsync(new BookingKey(2));

            var shapes = await session.BookingShapes().ToListAsync();
            var stays = await session.AllStays().ToListAsync();
            var owners = await session.AllOptionalPairOwners().ToListAsync();

            // JSON round-trip of 1-part (scalar) and multi-part (object) typed keys.
            var roomKeyJson = JsonSerializer.Serialize(new RoomKey(1));
            var roomKeyBack = JsonSerializer.Deserialize<RoomKey>(roomKeyJson);
            var altKeyJson = JsonSerializer.Serialize(b1!.Room, CamelCaseOptions);

            var altKeyBack = JsonSerializer.Deserialize<RoomByTenantIdAndCode>(
                altKeyJson,
                CamelCaseOptions
            );

            return
            [
                $"room:{loadedRoom!.Name}",
                $"parent:{loadedParent!.Name}",
                $"child:{loadedChild!.Parent.TenantId}/{loadedChild.Parent.Id}",
                $"b1:{b1.Room.TenantId}/{b1.Room.Code}|{b1.AliasedRoom.TenantId}/{b1.AliasedRoom.Code}|{b1.OptionalRoom?.Code ?? "-"}|{b1.GlobalRoom.GlobalCode}",
                $"b2:{b2!.Room.Code}|{b2.OptionalRoom?.Code ?? "-"}|{b2.GlobalRoom.GlobalCode}",
                $"shape:{shapes[0].Room.Code}/{shapes[0].Room.Name}",
                "stays:"
                    + string.Join(
                        ",",
                        stays.Select(x =>
                            $"{x.Id}:{x.Room.GlobalCode}/{x.Backup?.GlobalCode ?? "-"}"
                        )
                    ),
                "owners:"
                    + string.Join(
                        ",",
                        owners.Select(x =>
                            $"{x.Id}:{(x.Room is { } r ? $"{r.TenantId}/{r.Code}" : "-")}"
                        )
                    ),
                $"json:{roomKeyJson}/{roomKeyBack == new RoomKey(1)}|{altKeyJson}/{altKeyBack == b1.Room}",
            ];
        });

        string[] expected =
        [
            "room:Alpha",
            "parent:P10",
            "child:10/100",
            "b1:10/A1|20/B2|-|G1",
            "b2:A1|A1|G2",
            "shape:A1/Alpha",
            "stays:1:G1/G2,2:G1/-",
            "owners:1:10/A1,2:-,3:-",
            "json:1/True|{\"tenantId\":10,\"code\":\"A1\"}/True",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Part3_queries_key_parameters_projections_backlinks_and_writes_hold_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddRoom(1, 10, "A1", "G1", "Alpha");
            await session.AddRoom(2, 10, "A2", "G2", "Beta");
            await session.AddRoom(3, 20, "B1", "G3", "Gamma");

            var roomA1 = new RoomByTenantIdAndCode(10, "A1");
            var roomA2 = new RoomByTenantIdAndCode(10, "A2");
            var roomB1 = new RoomByTenantIdAndCode(20, "B1");
            var global1 = new RoomByGlobalCode("G1");
            var global2 = new RoomByGlobalCode("G2");

            // Write by typed alternate keys (including optional key).
            var b1 = await session.AddBookingByKeys(1, 10, 20, roomA1, roomB1, roomA2, global1);

            // Write by parts (including nullable part null).
            var b2 = await session.AddBookingByParts(2, 10, 20, "A1", "B1", null, "G2");

            // Write from a record holding alternate keys in a batch.
            await session.AddBookingsBatch([
                new BookingInput(3, 10, 20, roomA2, roomB1, null, global2),
            ]);

            // Write via `with` binding (`returning r.code` -> `b.room.code = rcode`).
            var b4 = await session.AddRoomAndBookingByReturning(4, 4, 30, "C1", "G4", "Delta");

            // Query by alternate key parameter + key projections.
            var forA1 = await session.BookingsByRoom(roomA1).ToListAsync();

            // Optional key parameter: omitted returns all; provided filters.
            var allBookings = await session.BookingsByOptionalRoom().ToListAsync();
            var filteredA2 = await session.BookingsByOptionalRoom(roomA2).ToListAsync();

            // Null test on optional reference + clearing optional reference with `= null`.
            var withoutOptBefore = await session.BookingsWithoutOptionalRoom().ToListAsync();
            var cleared = await session.ClearBookingOptionalRoom(1);
            var withoutOptAfter = await session.BookingsWithoutOptionalRoom().ToListAsync();

            // Update by key within the same tenant succeeds.
            var moved = await session.MoveBookingRoom(2, roomA2);

            // Backlink collection on Room correlates on both tenant_id and code.
            var roomsWithBookings = await session.RoomsWithBookings().ToListAsync();

            // Keyless entity: write by key, query by key, and backlink collection.
            await session.AddKeylessRoom("K1", "Keyless One");
            await session.AddKeylessRoom("K2", "Keyless Two");
            await session.AddKeylessNoteByKey(1, new KeylessRoomByCode("K1"));
            await session.AddKeylessNoteByKey(2, null);
            var notesForK1 = await session
                .KeylessNotesByRoom(new KeylessRoomByCode("K1"))
                .ToListAsync();
            var keylessRooms = await session.KeylessRoomsWithNotes().ToListAsync();

            // All-shared optional `is not null` + key projection + grouped `&& o.room is null`.
            await session.AddOptionalPairOwner(1, 10, "A1");
            await session.AddOptionalPairOwner(2, 10, null);
            await session.AddOptionalPairOwner(3, null, "A1");
            var presentOwners = await session.PresentOptionalPairOwners().ToListAsync();
            var missingForId1 = await session.MissingOptionalPairOwnerById(1).ToListAsync();
            var missingForId2 = await session.MissingOptionalPairOwnerById(2).ToListAsync();

            return
            [
                $"b1:{b1.Room.TenantId}/{b1.Room.Code}|{b1.OptionalRoom?.Code ?? "-"}",
                $"b2:{b2.Room.Code}|{b2.OptionalRoom?.Code ?? "-"}",
                $"b4:{b4.Room.TenantId}/{b4.Room.Code}",
                "forA1:"
                    + string.Join(
                        ",",
                        forA1.Select(x =>
                            $"{x.Id}:{x.Room.Code}/{x.OptionalRoom?.Code ?? "-"}/{x.GlobalRoom.GlobalCode}"
                        )
                    ),
                $"allCount:{allBookings.Count}",
                "filteredA2:"
                    + string.Join(",", filteredA2.Select(x => $"{x.Id}:{x.RoomCode}/{x.RoomName}")),
                "withoutBefore:" + string.Join(",", withoutOptBefore.Select(x => x.Id)),
                $"clearedOpt:{cleared!.OptionalRoom?.Code ?? "-"}",
                "withoutAfter:" + string.Join(",", withoutOptAfter.Select(x => x.Id)),
                $"moved:{moved!.Room.TenantId}/{moved.Room.Code}",
                "backlinks:"
                    + string.Join(
                        ",",
                        roomsWithBookings.Select(r =>
                            $"{r.Code}:[{string.Join(";", r.Bookings.Select(b => b.Id).OrderBy(x => x))}]"
                        )
                    ),
                "keylessNotes:"
                    + string.Join(",", notesForK1.Select(x => $"{x.Id}:{x.Room?.Code ?? "-"}")),
                "keylessBacklinks:"
                    + string.Join(
                        ",",
                        keylessRooms.Select(r =>
                            $"{r.Code}:[{string.Join(";", r.Notes.Select(n => n.Id).OrderBy(x => x))}]"
                        )
                    ),
                "presentOwners:"
                    + string.Join(
                        ",",
                        presentOwners.Select(o =>
                            $"{o.Id}:{o.Room!.Value.TenantId}/{o.Room.Value.Code}"
                        )
                    ),
                $"missingForId1:{missingForId1.Count}",
                "missingForId2:" + string.Join(",", missingForId2.Select(o => o.Id)),
            ];
        });

        string[] expected =
        [
            "b1:10/A1|A2",
            "b2:A1|-",
            "b4:30/C1",
            "forA1:1:A1/A2/G1,2:A1/-/G2",
            "allCount:4",
            "filteredA2:3:A2/Beta",
            "withoutBefore:2,3,4",
            "clearedOpt:-",
            "withoutAfter:1,2,3,4",
            "moved:10/A2",
            "backlinks:A1:[1],A2:[2;3],B1:[],C1:[4]",
            "keylessNotes:1:K1",
            "keylessBacklinks:K1:[1],K2:[]",
            "presentOwners:1:10/A1",
            "missingForId1:0",
            "missingForId2:2",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Part3_shared_part_mismatch_throws_and_writes_nothing_on_insert_and_update_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddRoom(1, 10, "A1", "G1", "Alpha");
            await session.AddRoom(2, 20, "B1", "G2", "Beta");

            var roomA1 = new RoomByTenantIdAndCode(10, "A1");
            var roomB1 = new RoomByTenantIdAndCode(20, "B1");
            var global1 = new RoomByGlobalCode("G1");

            // Insert mismatch: tenant_id is 10, but room is (20, "B1") -> C# guard throws SharedPartMismatchException.
            var insertThrew = false;

            try
            {
                await session.AddBookingByKeys(1, 10, 20, roomB1, roomB1, null, global1);
            }
            catch (SharedPartMismatchException ex)
            {
                insertThrew = ex.Member == "tenant_id" && ex.Reference == "room";
            }

            var afterInsert = await session.BookingsByOptionalRoom().ToListAsync();

            // Seed a valid booking in tenant 10, then try to update its room to tenant 20's room -> SQL guard throws.
            await session.AddBookingByKeys(1, 10, 20, roomA1, roomB1, null, global1);

            var updateThrew = false;

            try
            {
                await session.MoveBookingRoom(1, roomB1);
            }
            catch (SharedPartMismatchException ex)
            {
                updateThrew = ex.Member == "tenant_id" && ex.Reference == "room";
            }

            var loaded = await session.GetAsync(new BookingKey(1));

            return
            [
                $"insertThrew:{insertThrew}",
                $"countAfterFailedInsert:{afterInsert.Count}",
                $"updateThrew:{updateThrew}",
                $"roomAfterFailedUpdate:{loaded!.Room.TenantId}/{loaded.Room.Code}",
            ];
        });

        string[] expected =
        [
            "insertThrew:True",
            "countAfterFailedInsert:0",
            "updateThrew:True",
            "roomAfterFailedUpdate:10/A1",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Dotted_reference_part_shared_with_plain_member_holds_foreign_key_on_both_databases()
    {
        var yearOne = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var yearTwo = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var roomOne = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var roomTwo = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var unknownRoom = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var markOne = Guid.Parse("01010101-0101-0101-0101-010101010101");
        var markCrossYear = Guid.Parse("02020202-0202-0202-0202-020202020202");
        var markMissingRoom = Guid.Parse("03030303-0303-0303-0303-030303030303");

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddYear(yearOne);
            await session.AddYear(yearTwo);
            await session.AddClassroom(roomOne, new YearKey(yearOne), "Math");
            await session.AddClassroom(roomTwo, new YearKey(yearTwo), "History");

            // Valid mark: roomOne belongs to yearOne.
            await session.AddMark(markOne, yearOne, roomOne);

            // Cross-year mark: roomOne belongs to yearOne, not yearTwo, so the composite FK refuses it.
            var crossYearRefused = await RefusedAsync(async () =>
                await session.AddMark(markCrossYear, yearTwo, roomOne)
            );

            // Unknown classroom id is refused by the composite FK.
            var missingRoomRefused = await RefusedAsync(async () =>
                await session.AddMark(markMissingRoom, yearOne, unknownRoom)
            );

            // Deleting roomOne while Mark references it is refused by the FK.
            var deleteWhileReferencedRefused = await RefusedAsync(async () =>
                await session.RemoveClassroom(roomOne)
            );

            var loaded = (await session.GetAsync(new MarkKey(markOne)))!;
            var shapes = await session.MarkShapes().ToListAsync();

            await session.RemoveMark(markOne);
            var removedRoom = await session.RemoveClassroom(roomOne);

            return
            [
                $"crossYear:{crossYearRefused}",
                $"missingRoom:{missingRoomRefused}",
                $"deleteRefused:{deleteWhileReferencedRefused}",
                $"key:{loaded.Classroom == new ClassroomKey(roomOne)}",
                "shapes:"
                    + string.Join(",", shapes.Select(x => $"{x.Id == markOne}:{x.Classroom.Name}")),
                $"removedRoom:{removedRoom}",
            ];
        });

        var expected = new[]
        {
            "crossYear:True",
            "missingRoom:True",
            "deleteRefused:True",
            "key:True",
            "shapes:True:Math",
            "removedRoom:1",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static async Task AssertBookingBehaviorAsync(
        string connectionString,
        bool isPostgres,
        string roomTable,
        string bookingTable
    )
    {
        // Seed two rooms in two tenants: (tenant 1, code 'A1', global 'G1') and (tenant 2, code 'B2', global 'G2').
        await ExecAsync(
            connectionString,
            isPostgres,
            $"INSERT INTO {roomTable} (id, tenant_id, code, global_code, name) VALUES (1, 1, 'A1', 'G1', 'R1'), (2, 2, 'B2', 'G2', 'R2')"
        );

        // Valid row: tenant 1 -> 'A1', org 2 -> 'B2', optional room NULL, global_room 'G1'.
        await ExecAsync(
            connectionString,
            isPostgres,
            $"INSERT INTO {bookingTable} (id, tenant_id, org_id, room_code, aliased_room_code, optional_room_code, global_room_global_code) "
                + "VALUES (1, 1, 2, 'A1', 'B2', NULL, 'G1')"
        );

        // Valid row with optional_room populated in same tenant.
        await ExecAsync(
            connectionString,
            isPostgres,
            $"INSERT INTO {bookingTable} (id, tenant_id, org_id, room_code, aliased_room_code, optional_room_code, global_room_global_code) "
                + "VALUES (2, 1, 2, 'A1', 'B2', 'A1', 'G1')"
        );

        // Cross-tenant room_code ('B2' belongs to tenant 2, not tenant 1) is refused.
        await Assert
            .That(async () =>
                await ExecAsync(
                    connectionString,
                    isPostgres,
                    $"INSERT INTO {bookingTable} (id, tenant_id, org_id, room_code, aliased_room_code, optional_room_code, global_room_global_code) "
                        + "VALUES (3, 1, 2, 'B2', 'B2', NULL, 'G1')"
                )
            )
            .ThrowsException();

        // Cross-tenant aliased_room_code ('A1' belongs to tenant 1, not org_id 2) is refused.
        await Assert
            .That(async () =>
                await ExecAsync(
                    connectionString,
                    isPostgres,
                    $"INSERT INTO {bookingTable} (id, tenant_id, org_id, room_code, aliased_room_code, optional_room_code, global_room_global_code) "
                        + "VALUES (4, 1, 2, 'A1', 'A1', NULL, 'G1')"
                )
            )
            .ThrowsException();

        // Cross-tenant optional_room_code ('B2' belongs to tenant 2, not tenant 1) is refused.
        await Assert
            .That(async () =>
                await ExecAsync(
                    connectionString,
                    isPostgres,
                    $"INSERT INTO {bookingTable} (id, tenant_id, org_id, room_code, aliased_room_code, optional_room_code, global_room_global_code) "
                        + "VALUES (5, 1, 2, 'A1', 'B2', 'B2', 'G1')"
                )
            )
            .ThrowsException();

        // Updating referenced Room.code while Booking points to it is refused.
        await Assert
            .That(async () =>
                await ExecAsync(
                    connectionString,
                    isPostgres,
                    $"UPDATE {roomTable} SET code = 'A1-NEW' WHERE id = 1"
                )
            )
            .ThrowsException();

        // Deleting Room 1 while referenced by global_room (@when_deleted(restrict)) is refused.
        await Assert
            .That(async () =>
                await ExecAsync(
                    connectionString,
                    isPostgres,
                    $"DELETE FROM {roomTable} WHERE id = 1"
                )
            )
            .ThrowsException();
    }

    // Every booking but the second is without the reference, and the last one is of another tenant (#117).
    [Test]
    public async Task An_optional_reference_with_a_shared_part_is_compared_as_absent_where_it_is_absent()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddRoom(1, 10, "A1", "G1", "Alpha");
            await session.AddRoom(2, 20, "A1", "G2", "Beta");
            await session.AddRoom(3, 10, "A2", "G3", "Gamma");

            await session.AddBookingByParts(1, 10, 10, "A1", "A1", null, "G1");
            await session.AddBookingByParts(2, 10, 10, "A1", "A1", "A1", "G1");
            await session.AddBookingByParts(3, 10, 10, "A1", "A1", "A2", "G1");
            await session.AddBookingByParts(4, 20, 20, "A1", "A1", null, "G2");
            await session.AddBookingByParts(5, 20, 20, "A1", "A1", "A1", "G2");

            var room = new RoomByTenantIdAndCode(10, "A1");

            var equal = await session.BookingsInOptionalRoom(room).ToListAsync();
            var byParts = await session.BookingsInOptionalRoomByParts(10, "A1").ToListAsync();
            var ofTenant = await session.BookingsOfOptionalTenant(10).ToListAsync();
            var outside = await session.BookingsOutsideOptionalRoom(room).ToListAsync();
            var holding = await session.TenantsWithOptionalRoom("A1").ToListAsync();
            var moved = await session.MoveOutOfOptionalRoom(room);
            var left = await session.BookingsOfOptionalTenant(10).ToListAsync();
            var removed = await session.RemoveFromOptionalRoom(new RoomByTenantIdAndCode(10, "A2"));
            var kept = await session.BookingIds().ToListAsync();

            return
            [
                $"equal:{string.Join(',', equal.Select(x => x.Id))}",
                $"parts:{string.Join(',', byParts.Select(x => x.Id))}",
                $"tenant:{string.Join(',', ofTenant.Select(x => x.Id))}",
                $"outside:{string.Join(',', outside.Select(x => x.Id))}",
                $"holding:{string.Join(',', holding.Select(x => x.Id))}",
                $"moved:{moved}",
                $"left:{string.Join(',', left.Select(x => x.Id))}",
                $"removed:{removed}",
                $"kept:{string.Join(',', kept.Select(x => x.Id))}",
            ];
        });

        var expected = new[]
        {
            "equal:2",
            "parts:2",
            "tenant:2,3",
            "outside:3,5",
            "holding:1,2",
            "moved:1",
            "left:3",
            "removed:1",
            "kept:1,2,4,5",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_optional_reference_with_a_shared_part_is_found_by_an_index_over_both_parts(
        string provider
    )
    {
        var isPostgres = provider == "postgres";
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory = isPostgres
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await harness.ExecuteAsync(
            isPostgres
                ? "CREATE INDEX by_optional_room ON reference_keys.booking (tenant_id, optional_room_code)"
                : "CREATE INDEX \"reference_keys.by_optional_room\" ON \"reference_keys.booking\" (tenant_id, optional_room_code)"
        );

        await using var session = await factory.OpenSessionAsync();
        await session.BookingsInOptionalRoom(new RoomByTenantIdAndCode(10, "A1")).ToListAsync();

        // The values of the parameters, in their order, for what plans a statement that has none.
        var sql = log.Entries[^1].Sql.Replace("$1", "10").Replace("$2", "'A1'");

        var plan = string.Join(
            '\n',
            await harness.RowsAsync(
                isPostgres
                    ? "SET enable_seqscan = off; EXPLAIN " + sql
                    : "EXPLAIN QUERY PLAN " + sql
            )
        );

        await Assert
            .That(plan)
            .Contains(
                isPostgres
                    ? "Index Cond: ((tenant_id = 10) AND (optional_room_code = 'A1'::text))"
                    : "by_optional_room (tenant_id=? AND optional_room_code=?)"
            );
    }

    private static async Task<bool> RefusedAsync(Func<Task> action)
    {
        try
        {
            await action();

            return false;
        }
        catch (DbException)
        {
            return true;
        }
    }

    private static async Task ExecAsync(string connectionString, bool isPostgres, string sql)
    {
        if (isPostgres)
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync();
        }
        else
        {
            await using var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync();
            await using var pragma = new SqliteCommand("PRAGMA foreign_keys = ON;", conn);
            await pragma.ExecuteNonQueryAsync();
            await using var cmd = new SqliteCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
