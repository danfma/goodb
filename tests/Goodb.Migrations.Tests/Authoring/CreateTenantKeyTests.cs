namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a default of the session on a column of a composite key (062).</summary>
public class CreateTenantKeyTests
{
    private const string Plain = "tenant_id: Uuid;";

    private const string Defaulted = "tenant_id: Uuid @default(session::tenant_id);";

    private static string Schema(string tenant) =>
        "module app; session tenant_id: Uuid; "
        + $"entity Note {{ {tenant} id: Int; rules {{ primary(tenant_id, id) }} }}";

    private static string First(string tenant) => Schemas.Created([], Schema(tenant));

    [Test]
    public async Task The_first_migration_writes_the_default()
    {
        await Assert.That(First(Defaulted)).Contains("@default(session::tenant_id)");
    }

    [Test]
    public async Task A_default_that_is_added_is_altered()
    {
        var text = Schemas.Created([First(Plain)], Schema(Defaulted));

        await Assert.That(text).Contains($"alter {Defaulted.TrimEnd(';')}");
    }

    [Test]
    public async Task A_default_that_is_gone_is_altered()
    {
        var text = Schemas.Created([First(Defaulted)], Schema(Plain));

        await Assert.That(text).Contains($"alter {Plain.TrimEnd(';')}");
    }
}
