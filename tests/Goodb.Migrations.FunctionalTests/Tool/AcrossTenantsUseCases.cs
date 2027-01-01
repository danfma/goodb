namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Issue #419: <c>across_tenants: true</c> comes to rules that a database has already, and it is the same database to
/// <c>status</c> and to <c>create</c> (118).
/// </summary>
public sealed class AcrossTenantsUseCases
{
    private const string Shops = """
        module market

        session tenant_id: Uuid

        entity Shop {
          id: Int @primary
          tenant_id: Uuid
          subdomain: String
          code: String
          open: Bool

          rules {
            postgres::policy(tenant_id == session.tenant_id)
            unique(subdomain, code)
            unique(code, where: open)
          }
        }
        """;

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task The_word_changes_nothing_of_a_database(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shops);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        run.Schema(
            Shops
                .Replace(
                    "unique(subdomain, code)",
                    "unique(subdomain, code, across_tenants: true)",
                    StringComparison.Ordinal
                )
                .Replace(
                    "where: open)",
                    "where: open, across_tenants: true)",
                    StringComparison.Ordinal
                )
        );

        var strict = await run.StatusAsync("--strict", "--check");

        await Assert.That(strict.Output).Contains("State: UpToDate").Because(strict.Transcript);
        await Assert.That(strict.Error.Trim()).IsEmpty();

        await run.RunAsync("create", "--name", "nothing");

        await Assert.That(File.Exists(run.PathOfMigration("0002_nothing.goml"))).IsFalse();

        var table = database.Table("market", "shop");

        await database.ExecuteAsync(Row(table, 1, "0a000000-0000-0000-0000-000000000001"));

        // The row of another tenant, which the rule is meant to refuse.
        await Assert
            .That(async () =>
                await database.ExecuteAsync(Row(table, 2, "0a000000-0000-0000-0000-000000000002"))
            )
            .Throws<System.Data.Common.DbException>();
    }

    private static string Row(string table, int id, string tenant) =>
        $"INSERT INTO {table} (id, tenant_id, subdomain, code, open) VALUES ({id}, '{tenant}', 'north', 'a', true)";
}
