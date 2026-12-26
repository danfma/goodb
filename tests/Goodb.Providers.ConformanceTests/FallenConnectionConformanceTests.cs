using System;
using System.Data.Common;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A session of PostgreSQL whose connection the server has ended.</summary>
public sealed class FallenConnectionConformanceTests
{
    // Rolling back after the failure of a statement is what every caller does, so it must not take its place.
    [Test]
    public async Task A_rollback_after_the_failure_that_ended_the_connection_says_nothing()
    {
        await using var database = await CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await EndAsync(database, session);

        await Assert
            .That(async () => await session.ExecuteAsync(new PreparedStatement("SELECT 1")))
            .Throws<DbException>();

        await session.RollbackAsync();
    }

    // Nothing has failed before it, so the rollback is who has to say it.
    [Test]
    public async Task A_rollback_that_is_first_to_meet_the_ended_connection_says_so()
    {
        await using var database = await CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await EndAsync(database, session);

        await Assert.That(async () => await session.RollbackAsync()).Throws<DbException>();
    }

    private static async Task EndAsync(AppliedDatabase database, IDbSession session)
    {
        var process = 0;

        await foreach (
            var id in session.QueryAsync(
                new PreparedStatement("SELECT pg_backend_pid()"),
                static x => x.GetValue<int>(0)
            )
        )
        {
            process = id;
        }

        // It waits until the process is gone.
        await database.ExecuteAsync($"SELECT pg_terminate_backend({process}, 10000)");
    }
}
