using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The harness cleans up after a schema that cannot be created.</summary>
public sealed class ProviderHarnessTests
{
    [Test]
    public async Task A_failed_schema_creation_leaves_no_container_behind()
    {
        var connectionString = string.Empty;

        await Assert
            .That(async () =>
                await ProviderHarness.StartPostgresAsync(created =>
                {
                    connectionString = created;

                    throw new InvalidOperationException("The schema cannot be created.");
                })
            )
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () =>
            {
                await using var connection = new NpgsqlConnection(
                    connectionString + ";Pooling=false;Timeout=5"
                );

                await connection.OpenAsync();
            })
            .Throws<NpgsqlException>();
    }
}
