using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations;
using Goodb.Migrations.MigrationDdl;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Outlet;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 027: tables in the database schemas that <c>@table</c> and <c>@schema</c> name.</summary>
public sealed class SchemaNameTests
{
    [Test]
    [Arguments(
        "postgres",
        "CREATE SCHEMA legacy;",
        "legacy.tb_buyers",
        "public.tb_purchases",
        "public.jotting"
    )]
    [Arguments("sqlite", "", "tb_buyers", "tb_purchases", "\"public.jotting\"")]
    public async Task Tables_created_by_hand_in_other_schemas_are_read_and_written(
        string provider,
        string setup,
        string buyers,
        string purchases,
        string jottings
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);

        await harness.ExecuteAsync(
            $"{setup} CREATE TABLE {buyers} (id integer PRIMARY KEY, name text NOT NULL UNIQUE); "
                + $"CREATE TABLE {purchases} (id integer PRIMARY KEY, label text NOT NULL, "
                + $"buyer_id integer NOT NULL REFERENCES {buyers} (id)); "
                + $"CREATE TABLE {jottings} (id integer PRIMARY KEY, body text NOT NULL);"
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBuyer(1, "Borges");
        await session.AddPurchase(1, "Fictions", 1);
        await session.AddPurchase(2, "El Aleph", 1);
        await session.AddPurchase(3, "To remove", 1);
        await session.RelabelPurchase(1, "Ficciones");
        await session.RemovePurchase(3);
        await session.AddJotting(1, "kept");

        var written = (await session.Buyers().ToListAsync()).Single();
        var read = await session.PurchasesOf("Borges").ToListAsync();

        await Assert
            .That(written.Purchases.Select(x => x.Label))
            .IsEquivalentTo(["Ficciones", "El Aleph"]);

        await Assert
            .That(read.Select(x => $"{x.Label} of {x.Buyer}"))
            .IsEquivalentTo(["Ficciones of Borges", "El Aleph of Borges"]);

        await Assert
            .That((await session.Jottings().ToListAsync()).Select(x => x.Body))
            .IsEquivalentTo(["kept"]);

        await Assert
            .That(await harness.RowsAsync($"SELECT buyer_id FROM {purchases} ORDER BY id"))
            .IsEquivalentTo(["1", "1"]);
    }

    [Test]
    public async Task Postgres_schema_creation_puts_each_table_in_its_schema()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT schemaname || '.' || tablename FROM pg_tables "
                        + "WHERE tablename IN ('tb_buyers', 'tb_purchases', 'jotting') ORDER BY 1"
                )
            )
            .IsEquivalentTo(["legacy.tb_buyers", "public.jotting", "public.tb_purchases"]);

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT confrelid::regclass::text FROM pg_constraint "
                        + "WHERE contype = 'f' AND conrelid = 'public.tb_purchases'::regclass"
                )
            )
            .IsEquivalentTo(["legacy.tb_buyers"]);
    }

    [Test]
    public async Task Sqlite_schema_creation_drops_the_schema_of_a_name_with_two_parts()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT name FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('tb_buyers', 'tb_purchases', 'public.jotting') ORDER BY name"
                )
            )
            .IsEquivalentTo(["public.jotting", "tb_buyers", "tb_purchases"]);
    }

    [Test]
    public async Task Creating_the_schema_public_needs_no_right_to_create_schemas()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        var restricted = await RestrictedRoleAsync(harness);

        var sql = EntityBindings.Get<Jotting>().CreateSchemaSql(DialectId.PostgreSql);

        await using var connection = new NpgsqlConnection(restricted);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);

        await Assert.That(async () => await command.ExecuteNonQueryAsync()).ThrowsNothing();
    }

    [Test]
    public async Task Schema_creation_makes_public_again_when_it_is_missing()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        // The types that the assembly prepares its databases with live there.
        await harness.ExecuteAsync("DROP SCHEMA public CASCADE;");

        await harness.ExecuteAsync(
            EntityBindings.Get<Jotting>().CreateSchemaSql(DialectId.PostgreSql)
        );

        await Assert
            .That(await harness.RowsAsync("SELECT to_regnamespace('public') IS NOT NULL"))
            .IsEquivalentTo(["True"]);
    }

    [Test]
    public async Task A_migration_creates_the_missing_schema_and_leaves_public_alone()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await Assert.That(await Migrate(harness.ConnectionString, Outlet())).IsNull();

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT schemaname || '.' || tablename FROM pg_tables "
                        + "WHERE tablename IN ('tb_buyers', 'tb_purchases', 'jotting') ORDER BY 1"
                )
            )
            .IsEquivalentTo(["legacy.tb_buyers", "public.jotting", "public.tb_purchases"]);
    }

    [Test]
    public async Task A_migration_of_public_alone_needs_no_right_to_create_schemas()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        var restricted = await RestrictedRoleAsync(harness);
        var outlet = Outlet();

        var publicOnly = outlet with
        {
            Schemas = ["public"],
            Tables = [outlet.Tables.Single(x => x.Name == "jotting")],
        };

        await Assert.That(await Migrate(restricted, publicOnly)).IsNull();

        await Assert
            .That(await harness.RowsAsync("SELECT to_regclass('public.jotting')::text"))
            .IsEquivalentTo(["jotting"]);
    }

    // The generator and the migrations each write this statement, from code that cannot be shared.
    [Test]
    [Arguments(DialectId.PostgreSql)]
    [Arguments(DialectId.Sqlite)]
    public async Task Schema_creation_and_migrations_write_one_statement_for_a_schema(
        DialectId dialect
    )
    {
        var renderer = MigrationDdlRenderers.For(dialect);

        foreach (
            var binding in new IEntityBinding[]
            {
                EntityBindings.Get<Buyer>(),
                EntityBindings.Get<Jotting>(),
            }
        )
        {
            await Assert
                .That(renderer.Render(new CreateSchemaOperation(binding.Schema)) ?? "")
                .IsEqualTo(binding.CreateSchemaSql(dialect));
        }
    }

    // The connection of a role that may use the schema public, and may not create a schema. A role belongs to the
    // whole server, so its name comes from the database.
    private static async Task<string> RestrictedRoleAsync(ProviderHarness harness)
    {
        var owner = new NpgsqlConnectionStringBuilder(harness.ConnectionString);
        var role = $"{owner.Database}_tenant";

        await harness.ExecuteAsync(
            $"CREATE ROLE {role} LOGIN PASSWORD 'tenant'; "
                + $"GRANT USAGE, CREATE ON SCHEMA public TO {role};"
        );

        return new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "tenant",
        }.ConnectionString;
    }

    // The tables of this module alone, of all that the generator registered.
    private static SchemaSnapshot Outlet()
    {
        var all = SchemaSnapshotRegistry.Current!;

        return all with
        {
            Schemas = ["legacy", "public"],
            Tables =
            [
                .. all.Tables.Where(x => x.Name is "tb_buyers" or "tb_purchases" or "jotting"),
            ],
        };
    }

    private static async Task<string?> Migrate(string connectionString, SchemaSnapshot snapshot)
    {
        var directory = Directory.CreateTempSubdirectory("goodb_schema_").FullName;

        try
        {
            MigrationRunner.Create(snapshot, directory, "init");
            await using var dataSource = GoodbPostgres.CreateDataSource(connectionString);

            return (await MigrationRunner.ApplyAsync(dataSource, directory)).Refusal;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
