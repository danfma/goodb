using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Features 048 and 041: the items of a collection with a table are of the tenant of their owner. The statements here
// are written by hand, as a program with SQL of its own would, so that no statement of Goodb filters for the database.
public sealed class CollectionTablePolicyConformanceTests
{
    private const string RefusedByPolicy = "42501";

    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();

        foreach (var (tenant, id) in new[] { (North, 1), (South, 101) })
        {
            await using var session = await school.OpenAsync(tenant);
            await session.IsolatedAddFolder(
                id,
                new HashSet<string> { $"tag {id}" },
                [$"step {id}"]
            );
        }

        return school;
    }

    private static Task<IReadOnlyList<string>> TagsAsync(IsolatedSchool school) =>
        school.RowsAsOwnerAsync(
            "SELECT folder_id, value FROM isolation.folder_tags ORDER BY folder_id, value"
        );

    // A statement of the role that the policies hold, in a transaction with the tenant of its setting, or without one.
    private static async Task<(int Rows, string? First)> RunAsync(
        IsolatedSchool school,
        Guid? tenant,
        string sql
    )
    {
        await using var connection = new NpgsqlConnection(school.ApplicationConnection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using var setting = new NpgsqlCommand(
            "SELECT set_config('isolation.tenant_id', $1, true)",
            connection,
            transaction
        );

        setting.Parameters.Add(new NpgsqlParameter { Value = tenant?.ToString() ?? "" });
        await setting.ExecuteNonQueryAsync();

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var rows = 0;
        string? first = null;

        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                first ??= reader.GetValue(0).ToString();
                rows++;
            }

            rows = reader.RecordsAffected > rows ? reader.RecordsAffected : rows;
        }

        await transaction.CommitAsync();

        return (rows, first);
    }

    // 040: the key of the owner holds a reference that shares the tenant, and both tenants have the same operation and
    // code, so that only the tenant tells their rows apart.
    [Test]
    public async Task Items_under_a_key_with_a_shared_part_are_of_the_tenant_of_their_owner()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        foreach (var (tenant, tag) in new[] { (North, "north"), (South, "south") })
        {
            await using var session = await school.OpenAsync(tenant);
            var operation = new OperationKey(tenant, 1);
            await session.TenantKeyAddOperation(1, tag);
            await session.TenantKeyAddShift(operation, 1, new HashSet<string> { tag });
            await session.TenantKeyTagShift(operation, 1, "more " + tag);
        }

        await using var north = await school.OpenAsync(North);
        var shift = (await north.TenantKeyShifts().ToListAsync()).Single();

        await Assert.That(shift.Tags.Order()).IsEquivalentTo(["more north", "north"]);
        await Assert
            .That(await north.TenantKeyTagShift(new OperationKey(South, 1), 1, "planted"))
            .IsEqualTo(0);

        var seen = await RunAsync(school, North, "SELECT value FROM isolation.shift_tags");
        var deleted = await RunAsync(
            school,
            North,
            $"DELETE FROM isolation.shift_tags WHERE shift_tenant_id = '{South}'"
        );

        await Assert.That(seen.Rows).IsEqualTo(2);
        await Assert.That(deleted.Rows).IsEqualTo(0);
        var refused = await Assert
            .That(async () =>
                await RunAsync(
                    school,
                    North,
                    "INSERT INTO isolation.shift_tags (value, shift_tenant_id, shift_operation_id, shift_code) "
                        + $"VALUES ('planted', '{South}', 1, 1)"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(RefusedByPolicy);
    }

    [Test]
    [Arguments("folder_tags", "tag 101")]
    [Arguments("folder_steps", "step 101")]
    public async Task The_items_of_another_tenant_are_not_read(string table, string own)
    {
        await using var school = await SeededAsync();
        var sql = $"SELECT value FROM isolation.{table}";

        var south = await RunAsync(school, South, sql);
        var nobody = await RunAsync(school, tenant: null, sql);

        await Assert.That(south).IsEqualTo((1, own));
        await Assert.That(nobody.Rows).IsEqualTo(0);
    }

    [Test]
    [Arguments("INSERT INTO isolation.folder_tags (folder_id, value) VALUES (101, 'planted')")]
    [Arguments(
        "INSERT INTO isolation.folder_steps (folder_id, position, value) VALUES (101, 9, 'planted')"
    )]
    public async Task No_item_is_put_under_the_owner_of_another_tenant(string sql)
    {
        await using var school = await SeededAsync();

        var refused = await Assert
            .That(async () => await RunAsync(school, North, sql))
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(RefusedByPolicy);
    }

    [Test]
    public async Task No_item_of_another_tenant_is_changed_moved_or_removed()
    {
        await using var school = await SeededAsync();
        var before = await TagsAsync(school);

        var updated = await RunAsync(
            school,
            North,
            "UPDATE isolation.folder_tags SET value = 'taken' WHERE folder_id = 101"
        );

        var deleted = await RunAsync(
            school,
            North,
            "DELETE FROM isolation.folder_tags WHERE folder_id = 101"
        );

        var moved = await Assert
            .That(async () =>
                await RunAsync(
                    school,
                    North,
                    "UPDATE isolation.folder_tags SET folder_id = 101 WHERE folder_id = 1"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(updated.Rows).IsEqualTo(0);
        await Assert.That(deleted.Rows).IsEqualTo(0);
        await Assert.That(moved!.SqlState).IsEqualTo(RefusedByPolicy);
        await Assert.That(await TagsAsync(school)).IsEquivalentTo(before);
    }

    [Test]
    public async Task The_units_read_and_write_the_items_of_the_tenant_alone()
    {
        await using var school = await SeededAsync();

        await using (var session = await school.OpenAsync(North))
        {
            var changed = await session.IsolatedTagFolder(101, "taken");
            var replaced = await session.IsolatedRetagFolder(101, new HashSet<string>());
            var removed = await session.IsolatedUntagFolders("tag 101");
            var dropped = await session.IsolatedDropFolder(101);
            var tagged = await session.IsolatedTagFolder(1, "more");
            var sought = await session.IsolatedFoldersTagged("tag 101").ToListAsync();
            var folders = await session.IsolatedFolders().ToListAsync();

            await Assert.That((changed, replaced, dropped, tagged)).IsEqualTo((0, 0, 0, 1));
            await Assert.That(removed).IsEqualTo(1);
            await Assert.That(sought).IsEmpty();
            await Assert.That(folders.Select(x => x.Id)).IsEquivalentTo([1]);
            await Assert.That(folders[0].Tags).IsEquivalentTo(["tag 1", "more"]);
            await Assert.That(folders[0].Steps).IsEquivalentTo(["step 1", "more"]);
        }

        await Assert
            .That(await TagsAsync(school))
            .IsEquivalentTo(["1 more", "1 tag 1", "101 tag 101"]);
    }

    // What somebody undoes by hand is found where the table is first used, as with the table of an entity.
    [Test]
    public async Task A_table_of_items_that_lost_its_policy_is_refused()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.ExecuteAsOwnerAsync("DROP POLICY folder_tags_policy ON isolation.folder_tags");
        await using var session = await school.OpenAsync(North);

        var refused = await Assert
            .That(async () =>
                await session.IsolatedAddFolder(1, new HashSet<string> { "tag 1" }, ["step 1"])
            )
            .Throws<InvalidOperationException>();

        await Assert.That(refused!.Message).Contains("folder_tags");
        await Assert.That(await TagsAsync(school)).IsEmpty();
    }
}
