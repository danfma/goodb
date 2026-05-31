using Dormant.FunctionalTests.Domain.Scheduling;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Scheduling;

/// <summary>
/// Feature 012 inheritance/composition: <c>Resource</c> and <c>Booking</c> extend the
/// <c>abstract entity Timestamped</c>. Its members (<c>created_at</c>/<c>updated_at</c>) are flattened
/// onto the concrete table, and its entity-level <c>check (created_at &lt;= updated_at)</c> is enforced.
/// </summary>
public sealed class InheritanceUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Resource_carries_timestamps()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var resourceId = Guid.NewGuid();
        var created = T0;
        var updated = T0.AddHours(2);
        await session.CreateResource(resourceId, "inh-" + Guid.NewGuid(), created, updated);
        await session.CommitAsync();

        var loaded = await session.GetAsync<Resource>(resourceId);
        await Assert.That(loaded).IsNotNull();
        // Inherited members persist on the flattened Resource table.
        await Assert.That(loaded!.CreatedAt).IsEqualTo(created);
        await Assert.That(loaded.UpdatedAt).IsEqualTo(updated);
    }

    [Test]
    public async Task Inverted_timestamps_are_rejected()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();

        var rejected = await PostgresFixture.Throws(async () =>
        {
            // Inherited Timestamped check (created_at <= updated_at) → inverted pair rejected.
            await session.CreateResource(
                Guid.NewGuid(),
                "inh-" + Guid.NewGuid(),
                T0.AddHours(2),
                T0
            );
            await session.CommitAsync();
        });

        await Assert.That(rejected).IsTrue();
    }
}
