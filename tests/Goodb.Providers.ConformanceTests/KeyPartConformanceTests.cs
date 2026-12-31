using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.KeyParts;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 040: <c>reference.part</c> in a key, on both databases. The constraint has the columns that are written and
/// no other, <c>on conflict</c> finds it, and the key that it makes is referred to.
/// </summary>
public sealed class KeyPartConformanceTests
{
    private const string SheetOnPostgres =
        "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE conrelid = 'key_parts.sheet'::regclass AND contype = 'u'";

    private const string SheetOnSqlite =
        "SELECT (SELECT group_concat(name, ', ') FROM pragma_index_info(l.name)) "
        + "FROM pragma_index_list('key_parts.sheet') l WHERE l.origin = 'u'";

    [Test]
    public async Task The_unique_has_the_columns_that_are_written()
    {
        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");

        await using var npgsql = NpgsqlDataSource.Create(postgres.ConnectionString);
        await using var ofPostgres = npgsql.CreateCommand(SheetOnPostgres);

        await using var connection = new SqliteConnection(sqlite.ConnectionString);
        await connection.OpenAsync();
        await using var ofSqlite = connection.CreateCommand();
        ofSqlite.CommandText = SheetOnSqlite;

        await Assert
            .That((string?)await ofPostgres.ExecuteScalarAsync())
            .IsEqualTo("UNIQUE (tenant_id, enrollment_id, sheet_date)");
        await Assert
            .That((string?)await ofSqlite.ExecuteScalarAsync())
            .IsEqualTo("tenant_id, enrollment_id, sheet_date");
    }

    // What 'reference.part' is for: the key of the whole reference is not the one that was made by hand.
    [Test]
    [Arguments("postgres", "key_parts.wide", "key_parts.wide'::regclass")]
    [Arguments("sqlite", "\"key_parts.wide\"", "key_parts.wide")]
    public async Task The_key_of_a_whole_reference_is_not_found_on_a_table_with_the_exact_one(
        string provider,
        string table,
        string catalogued
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var day = new DateOnly(2026, 3, 2);
        var enrollment = new EnrollmentKey(1, 5);
        var columns =
            provider == "postgres"
                ? "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'u' AND conrelid = '"
                    + catalogued
                : "SELECT (SELECT group_concat(name, ', ') FROM pragma_index_info(l.name)) "
                    + $"FROM pragma_index_list('{catalogued}') l WHERE l.origin = 'u'";

        await Assert
            .That(await ScalarAsync(provider, harness, columns))
            .Contains("tenant_id, enrollment_id, student_id, sheet_date");

        await ScalarAsync(
            provider,
            harness,
            $"DROP TABLE {table}; CREATE TABLE {table} (id integer PRIMARY KEY, tenant_id integer, "
                + "student_id integer, sheet_date date, enrollment_id integer, "
                + "UNIQUE (tenant_id, enrollment_id, sheet_date))"
        );
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.SaveWide(1, 1, 9, day, enrollment))
            .Throws<DbException>()
            .WithMessageContaining("ON CONFLICT");
    }

    // Each row of a list (055) meets the key of the part, and one key twice is refused with nothing written.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_rows_of_a_list_meet_the_key_of_a_part(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var day = new DateOnly(2026, 3, 2);
        var first = new EnrollmentKey(1, 5);
        var second = new EnrollmentKey(1, 6);

        await session.AddEnrollment(1, 5, 9);
        await session.AddEnrollment(1, 6, 9);
        await session.SaveSheet(1, 1, 9, day, first, 6);
        await session.SaveSheets(1, 9, [new(2, day, 8, first), new(3, day, 7, second)]);

        var failure = await Assert
            .That(async () =>
                await session.SaveSheets(1, 9, [new(4, day, 1, first), new(5, day, 2, first)])
            )
            .Throws<DuplicateKeyInListException>();

        await Assert.That(failure!.Entity).IsEqualTo("key_parts.Sheet");

        await Assert
            .That(failure.Members.SequenceEqual(["tenant_id", "enrollment.id", "sheet_date"]))
            .IsTrue();

        var sheets = await session.Sheets().ToListAsync();

        await Assert
            .That(string.Join(",", sheets.Select(x => $"{x.Id}:{x.Marks}")))
            .IsEqualTo("1:8,3:7");
    }

    [Test]
    public async Task A_conflict_hits_the_key_and_a_reference_to_a_key_of_parts_is_followed()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var day = new DateOnly(2026, 3, 2);
            var enrollment = new EnrollmentKey(1, 5);

            await session.AddEnrollment(1, 5, 9);
            await session.SaveSheet(1, 1, 9, day, enrollment, 6);
            await session.SaveSheet(2, 1, 9, day, enrollment, 8);
            await session.AddGrade(1, 9, enrollment, 7);
            await session.AddRemark(3, 1, new GradeKey(1, 5));

            var sheets = await session.Sheets().ToListAsync();
            var remarks = await session.Remarks().ToListAsync();

            return
            [
                string.Join(",", sheets.Select(x => $"{x.Id}:{x.Marks}")),
                string.Join(",", remarks.Select(x => $"{x.Id}:{x.Grade.Score}")),
            ];
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo("1:8|3:7");
        await Assert.That(string.Join("|", sqlite)).IsEqualTo("1:8|3:7");
    }

    // The same of an index (096), which EnsureCreated makes on both databases.
    [Test]
    [Arguments(
        "postgres",
        "SELECT string_agg(indexdef, ' | ' ORDER BY indexname) FROM pg_indexes WHERE schemaname = 'key_parts' "
            + "AND tablename = 'seating' AND indexname <> 'seating_pkey'",
        "(enrollment_id, day DESC) | CREATE UNIQUE INDEX seating_tenant_id_enrollment_id_day_key ON "
            + "key_parts.seating USING btree (tenant_id, enrollment_id, day) WHERE (is_cancelled = false)"
    )]
    [Arguments(
        "sqlite",
        "SELECT group_concat(sql, ' | ') FROM (SELECT sql FROM sqlite_master WHERE type = 'index' "
            + "AND tbl_name = 'key_parts.seating' AND sql IS NOT NULL ORDER BY name)",
        "(\"enrollment_id\", \"day\" DESC) | CREATE UNIQUE INDEX \"key_parts.seating_tenant_id_enrollment_id_day_key\" "
            + "ON \"key_parts.seating\" (\"tenant_id\", \"enrollment_id\", \"day\") WHERE"
    )]
    public async Task An_index_has_the_columns_that_are_written(
        string provider,
        string catalogued,
        string expected
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await Assert.That(await ScalarAsync(provider, harness, catalogued)).Contains(expected);
    }

    // 'matched by' finds the partial unique index of a part, for one row and for each of a list; a row that the
    // condition leaves out meets nothing.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_hits_the_partial_unique_index_of_a_part(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var first = new EnrollmentKey(1, 5);
        var second = new EnrollmentKey(1, 6);

        await session.AddEnrollment(1, 5, 9);
        await session.AddEnrollment(1, 6, 9);
        await session.SaveSeating(1, 1, 9, 2, first, false, "first");
        await session.SaveSeating(2, 1, 9, 2, first, false, "again");
        await session.SaveSeating(3, 1, 9, 2, first, true, "cancelled");
        await session.SaveSeating(4, 1, 9, 2, second, false, "other");

        await session.AddSeatings(
            1,
            9,
            [new(5, 2, false, "met", first), new(6, 3, false, "new", first)]
        );

        var seatings = await session.Seatings().ToListAsync();

        await Assert
            .That(string.Join(",", seatings.Select(x => $"{x.Id}:{x.Note}")))
            .IsEqualTo("1:again,3:cancelled,4:other,6:new");
    }

    // The first row of the list meets the index and lends its place to no later one of its key.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_come_back_in_the_order_of_the_list_past_one_that_met_the_index(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var enrollment = new EnrollmentKey(1, 5);

        await session.AddEnrollment(1, 5, 9);
        await session.SaveSeating(1, 1, 9, 2, enrollment, false, "first");

        var placed = await session.PlaceSeatings(
            1,
            9,
            [
                new(200, 2, false, "met", enrollment),
                new(201, 3, false, "new", enrollment),
                new(200, 2, true, "cancelled", enrollment),
            ]
        );

        await Assert.That(placed.Select(x => x.Id).SequenceEqual([201, 200])).IsTrue();
    }

    // The check takes a class with a room and another thing without one, and nothing else (#290).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_check_reads_the_part_of_a_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddRoom(5, 1);

        await session.AddPlace(1, 1, "Class", new RoomKey(1, 5));
        await session.AddPlace(2, 1, "Break", null);

        await Assert
            .That(async () => await session.AddPlace(3, 1, "Class", null))
            .Throws<DbException>()
            .WithMessageContaining("place_class_has_room");

        await Assert
            .That(async () => await session.AddPlace(4, 1, "Lunch", new RoomKey(1, 5)))
            .Throws<DbException>()
            .WithMessageContaining("place_class_has_room");
    }

    // The tenant is there without a room, and the part that shares it is not: two breaks meet, and two classes do not.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_of_an_index_reads_a_shared_part_as_missing_without_the_reference(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddRoom(5, 1);

        await session.AddPlace(1, 1, "Class", new RoomKey(1, 5));
        await session.AddPlace(2, 1, "Class", new RoomKey(1, 5));
        await session.AddPlace(3, 1, "Break", null);

        await Assert
            .That(async () => await session.AddPlace(4, 1, "Break", null))
            .Throws<DbException>();

        var saved = await session.SaveRoomless(6, 1, "Break", "again");

        await Assert.That(saved.Id).IsEqualTo(3);
        await Assert.That(saved.Note).IsEqualTo("again");
    }

    [Test]
    [Arguments(
        "postgres",
        "SELECT pg_get_indexdef('key_parts.place_room'::regclass)",
        "(room_id, tenant_id) WHERE (room_id IS NOT NULL)"
    )]
    [Arguments(
        "sqlite",
        "SELECT sql FROM sqlite_master WHERE type = 'index' AND name LIKE '%place_room'",
        "(\"room_id\", \"tenant_id\") WHERE \"room_id\" IS NOT NULL"
    )]
    public async Task The_index_has_the_column_of_the_part_in_its_condition(
        string provider,
        string asked,
        string definition
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await Assert.That(await ScalarAsync(provider, harness, asked)).Contains(definition);
    }

    private static async Task<string?> ScalarAsync(
        string provider,
        ProviderHarness harness,
        string sql
    )
    {
        await using DbConnection connection =
            provider == "postgres"
                ? new NpgsqlConnection(harness.ConnectionString)
                : new SqliteConnection(harness.ConnectionString);

        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return (string?)await command.ExecuteScalarAsync();
    }
}
