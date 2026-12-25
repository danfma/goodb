using System.Data.Common;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 027: one constraint name in two database schemas, which SQLite has none of.</summary>
public sealed class TwinSchemaConformanceTests
{
    [Test]
    [Arguments("postgres", "twin_former.tb_former", "twin_latter.tb_latter")]
    [Arguments("sqlite", "tb_former", "tb_latter")]
    public async Task Both_tables_keep_their_key_and_unique_constraint(
        string provider,
        string former,
        string latter
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        foreach (var table in new[] { former, latter })
        {
            await harness.ExecuteAsync($"INSERT INTO {table} (id, code) VALUES (1, 'a')");

            await Assert
                .That(() =>
                    harness.ExecuteAsync($"INSERT INTO {table} (id, code) VALUES (1, 'b')")
                )
                .Throws<DbException>();

            await Assert
                .That(() =>
                    harness.ExecuteAsync($"INSERT INTO {table} (id, code) VALUES (2, 'a')")
                )
                .Throws<DbException>();
        }
    }
}
