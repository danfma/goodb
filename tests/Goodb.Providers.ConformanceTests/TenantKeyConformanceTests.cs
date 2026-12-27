using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 062: the tenant of the session in a key of several parts.
public sealed class TenantKeyConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();

        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    [Test]
    public async Task An_insert_that_leaves_the_tenant_out_returns_a_whole_key()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.OpenAsync(North);

        var added = await session.TenantKeyAddOperation(1, "first");
        var projected = await session.TenantKeyAddOperationReturning(2, "second");
        var read = await session.GetAsync<Operation>(new OperationKey(North, 1));

        await Assert.That(added.TenantId).IsEqualTo(North);
        await Assert.That(projected.TenantId).IsEqualTo(North);
        await Assert.That(projected.Id).IsEqualTo(2);
        await Assert.That(read!.Name).IsEqualTo("first");
    }

    [Test]
    public async Task A_binding_gives_its_whole_key_to_a_reference_that_shares_the_tenant()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.OpenAsync(North);

        await session.TenantKeyAddOperationWithStep(1, 10, "open");

        var step = (await ListAsync(session.TenantKeySteps())).Single();

        await Assert.That(step.TenantId).IsEqualTo(North);
        await Assert.That(step.Operation.Id).IsEqualTo(1);
        await Assert.That(step.Operation.Name).IsEqualTo("open");
    }

    // The shared part of the key is compared with the tenant that the insert takes (040).
    [Test]
    public async Task A_key_of_another_tenant_is_refused_by_the_reference()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.OpenAsync(North);

        await Assert
            .That(async () =>
                await session.TenantKeyAddStep(10, new OperationKey(South, 1), "planted")
            )
            .Throws<SharedPartMismatchException>();
    }

    [Test]
    public async Task An_upsert_finds_the_row_of_the_tenant_of_the_session()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        // The pool holds one connection: one session at a time.
        await using (var south = await school.OpenAsync(South))
        {
            await south.TenantKeyPutOperation(1, "south");
        }

        await using var north = await school.OpenAsync(North);
        await north.TenantKeyPutOperation(1, "first");
        var put = await north.TenantKeyPutOperation(1, "renamed");

        var rows = await school.RowsAsOwnerAsync(
            "SELECT tenant_id::text, name FROM isolation.operation ORDER BY tenant_id"
        );

        await Assert.That(put.TenantId).IsEqualTo(North);
        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[0]).Contains("renamed");
        await Assert.That(rows[1]).Contains("south");
    }

    [Test]
    public async Task A_tenant_that_is_written_wins_over_the_session_and_the_policy_refuses_another()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.OpenAsync(North);

        var own = await session.TenantKeyAddOperationOf(North, 1, "own");

        await Assert.That(own.TenantId).IsEqualTo(North);

        await Assert
            .That(async () => await session.TenantKeyAddOperationOf(South, 2, "planted"))
            .Throws<PostgresException>();
    }

    // The column has the default as well, for what writes the table by itself.
    [Test]
    public async Task The_column_of_the_key_has_the_default_of_the_session()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await school.ExecuteAsOwnerAsync(
            $"BEGIN; SELECT set_config('isolation.tenant_id', '{South}', true); "
                + "INSERT INTO isolation.operation (id, name) VALUES (7, 'by hand'); COMMIT;"
        );

        var tenants = await school.RowsAsOwnerAsync(
            "SELECT tenant_id::text FROM isolation.operation"
        );

        await Assert.That(tenants.Single()).IsEqualTo(South.ToString());
    }

    // SQLite keeps nobody apart, and the default works there as on PostgreSQL.
    [Test]
    public async Task SQLite_takes_the_tenant_of_the_session_into_the_key()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var session = await harness.Factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(North)
        );

        var added = await session.TenantKeyAddOperation(1, "first");
        var other = await session.TenantKeyAddOperationOf(South, 1, "written");
        await session.TenantKeyAddOperationWithStep(2, 10, "open");
        var put = await session.TenantKeyPutOperation(1, "renamed");
        var step = (await ListAsync(session.TenantKeySteps())).Single();
        var read = await session.GetAsync<Operation>(new OperationKey(North, 1));

        await Assert.That(added.TenantId).IsEqualTo(North);
        await Assert.That(other.TenantId).IsEqualTo(South);
        await Assert.That(step.TenantId).IsEqualTo(North);
        await Assert.That(step.Operation.Id).IsEqualTo(2);
        await Assert.That(put.Name).IsEqualTo("renamed");
        await Assert.That(read!.Name).IsEqualTo("renamed");
    }
}
