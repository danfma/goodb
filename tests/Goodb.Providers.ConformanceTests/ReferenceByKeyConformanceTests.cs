using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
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
