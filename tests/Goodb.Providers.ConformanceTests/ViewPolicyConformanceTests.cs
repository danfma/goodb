using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What a policy does through a view, which reads with the rights of who asks (099).</summary>
public sealed class ViewPolicyConformanceTests
{
    [Test]
    public async Task A_view_gives_the_rows_of_the_tenant_alone()
    {
        await using var school = await SeededAsync();

        await using (var north = await school.OpenAsync(IsolatedSchool.North))
        {
            await Assert.That(await CardsAsync(north)).IsEquivalentTo(["pupil 1"]);
            await Assert.That(await NamesAsync(north)).IsEquivalentTo(["pupil 1"]);
        }

        await using var south = await school.OpenAsync(IsolatedSchool.South);

        await Assert.That(await CardsAsync(south)).IsEquivalentTo(["pupil 101"]);
        await Assert.That(await NamesAsync(south)).IsEquivalentTo(["pupil 101"]);
    }

    [Test]
    public async Task A_session_without_values_throws()
    {
        await using var school = await SeededAsync();
        await using var session = await school.Sessions.OpenSessionAsync();

        await Assert
            .That(async () => await CardsAsync(session))
            .Throws<InvalidOperationException>();
        await Assert
            .That(async () => await NamesAsync(session))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_connection_of_the_application_with_the_values_of_another_tenant_is_refused()
    {
        await using var school = await SeededAsync();
        await using var connection = new NpgsqlConnection(school.ApplicationConnection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                $"SELECT set_config('isolation.tenant_id', '{IsolatedSchool.South}', true), set_config('isolation.clearance', '1', true)";

            await command.ExecuteNonQueryAsync();
        }

        await using var session = GoodbPostgres.CreateSession(
            connection,
            transaction,
            IsolatedSchool.ValuesOf(IsolatedSchool.North)
        );

        await Assert
            .That(async () => await NamesAsync(session))
            .Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("ALTER VIEW isolation.pupil_card RESET (security_invoker)")]
    [Arguments("ALTER VIEW isolation.pupil_card SET (security_invoker = false)")]
    [Arguments(
        "CREATE OR REPLACE VIEW isolation.pupil_card AS SELECT id, name FROM isolation.pupil"
    )]
    public async Task A_view_that_reads_as_its_owner_is_refused_also_under_another(string change)
    {
        await using var school = await SeededAsync();
        await school.ExecuteAsOwnerAsync(change);
        await using var session = await school.OpenAsync(IsolatedSchool.North);

        await Assert
            .That(async () => await CardsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("\"isolation\".\"pupil_card\"");

        await Assert
            .That(async () => await NamesAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("\"isolation\".\"pupil_card\"");
    }

    [Test]
    public async Task A_repaired_view_is_read_again()
    {
        await using var school = await SeededAsync();

        await school.ExecuteAsOwnerAsync(
            "ALTER VIEW isolation.pupil_card RESET (security_invoker)"
        );

        await using (var refused = await school.OpenAsync(IsolatedSchool.North))
        {
            await Assert
                .That(async () => await CardsAsync(refused))
                .Throws<InvalidOperationException>();
        }

        await school.ExecuteAsOwnerAsync(
            "ALTER VIEW isolation.pupil_card SET (security_invoker = on)"
        );

        await using var session = await school.OpenAsync(IsolatedSchool.North);

        await Assert.That(await CardsAsync(session)).IsEquivalentTo(["pupil 1"]);
    }

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        return school;
    }

    private static async Task<IReadOnlyList<string>> CardsAsync(ISession session) =>
        [.. (await session.IsolatedCards().ToListAsync<PupilCard>()).Select(x => x.Name)];

    private static async Task<IReadOnlyList<string>> NamesAsync(ISession session) =>
        [.. (await session.NamesOfTheView().ToListAsync<PupilName>()).Select(x => x.Name)];
}
