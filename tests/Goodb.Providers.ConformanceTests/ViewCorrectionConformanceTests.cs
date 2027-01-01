using System.Text.RegularExpressions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Status;
using Goodb.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 099: what <c>status</c> says to do about a view that differs from what the migrations made, done as it says. What a person gave the view stays
/// where PostgreSQL can replace it, and the message says so where it cannot (#407).
/// </summary>
public sealed partial class ViewCorrectionConformanceTests
{
    private const string Tables = """
        create module app
        create entity Sale { id: Int @primary; amount: Int; status: String }
        """;

    private const string Views = """
        module app
        create view PaidSale { from s in Sale where s.status == "paid" select { s.id; s.amount } }
        create view PaidId { from p in PaidSale select { p.id } }
        """;

    private const string Kept = """
        module app
        create @materialized view PaidSale { from s in Sale where s.status == "paid" select { s.id; s.amount } rules { primary(id) } }
        """;

    private const string Invoker = "WITH (security_invoker = true)";

    private const string Replaceable = "Run: CREATE OR REPLACE VIEW \"app\".\"paid_sale\"";

    private const string Dropped = "Its grants, its owner and its comments go with it";

    [Test]
    [Arguments(
        $"CREATE OR REPLACE VIEW app.paid_sale {Invoker} AS SELECT id, amount FROM app.sale"
    )]
    // The last column is new to it, and the options are those of the migrations again.
    [Arguments(
        $"DROP VIEW app.paid_id, app.paid_sale; CREATE VIEW app.paid_sale {Invoker} AS SELECT id FROM app.sale; CREATE VIEW app.paid_id {Invoker} AS SELECT p.id FROM app.paid_sale p"
    )]
    [Arguments("CREATE OR REPLACE VIEW app.paid_sale AS SELECT id, amount FROM app.sale")]
    public async Task A_view_that_can_be_replaced_keeps_what_a_person_gave_it(string changed)
    {
        await using var database = await AppliedAsync(Views);
        var role = await GivenToAsync(database, changed);

        var said = Said(await StatusAsync(database, Views));

        await Assert.That(said).Contains(Replaceable);
        await Assert.That(said).DoesNotContain("Drop it");

        await database.ExecuteAsync(StatementOf().Match(said).Groups["sql"].Value);

        await Assert.That(await HasItAsync(database, role)).IsEqualTo("true|what was paid");
        await AssertCorrectedAsync(database, Views);
    }

    [Test]
    [Arguments("SELECT id, amount::bigint AS amount FROM app.sale")]
    [Arguments("SELECT amount, id FROM app.sale")]
    [Arguments("SELECT amount FROM app.sale")]
    [Arguments("SELECT id, amount, status FROM app.sale")]
    public async Task A_view_that_cannot_be_replaced_is_dropped_and_its_grants_are_told(
        string query
    )
    {
        await using var database = await AppliedAsync(Views);

        var role = await GivenToAsync(
            database,
            $"DROP VIEW app.paid_id, app.paid_sale; CREATE VIEW app.paid_sale {Invoker} AS {query}; "
                + $"CREATE VIEW app.paid_id {Invoker} AS SELECT 1 AS id FROM app.paid_sale"
        );

        var said = Said(await StatusAsync(database, Views));

        await Assert.That(said).DoesNotContain("OR REPLACE");
        await Assert.That(said).Contains("Drop it");
        await Assert.That(said).Contains("'CREATE VIEW' that 'goodb migration script' writes");
        await Assert.That(said).Contains(Dropped);

        await Assert
            .That(said)
            .Contains(
                "Every view that reads it goes before it and is made again after, and loses its own"
            );

        var made = CreationsIn(Views);

        // PostgreSQL takes no replacement there.
        await Assert
            .That(() =>
                database.ExecuteAsync(made[0].Replace("CREATE VIEW", "CREATE OR REPLACE VIEW"))
            )
            .Throws<Npgsql.PostgresException>();

        await database.ExecuteAsync(
            $"DROP VIEW app.paid_id; DROP VIEW app.paid_sale; {string.Join(";", made)}"
        );

        await Assert.That(await HasItAsync(database, role)).IsEqualTo("false|");
        await AssertCorrectedAsync(database, Views);
    }

    [Test]
    public async Task An_option_that_a_replacement_would_take_is_told()
    {
        await using var database = await AppliedAsync(Views);

        await database.ExecuteAsync(
            "CREATE OR REPLACE VIEW app.paid_sale WITH (security_invoker = true, security_barrier = true) AS SELECT id, amount FROM app.sale"
        );

        var said = Said(await StatusAsync(database, Views));

        await Assert.That(said).Contains(Replaceable);
        await Assert.That(said).Contains("security_barrier=true goes, unless you add it");

        await database.ExecuteAsync(
            "DROP VIEW app.paid_id, app.paid_sale; CREATE VIEW app.paid_sale WITH (security_invoker = true, security_barrier = true) AS SELECT amount, id FROM app.sale"
        );

        var dropped = (await StatusAsync(database, Views)).Warnings.Single();

        await Assert.That(dropped).Contains("and its options (security_barrier=true), go with it");
    }

    [Test]
    public async Task A_materialized_view_is_dropped_and_its_grants_are_told()
    {
        await using var database = await AppliedAsync(Kept);

        var role = await GivenToAsync(
            database,
            "DROP MATERIALIZED VIEW app.paid_sale; CREATE MATERIALIZED VIEW app.paid_sale AS SELECT id, amount FROM app.sale; "
                + "CREATE UNIQUE INDEX paid_sale_pkey ON app.paid_sale (id)",
            "MATERIALIZED VIEW"
        );

        var said = Said(await StatusAsync(database, Kept));

        await Assert.That(said).DoesNotContain("OR REPLACE");

        await Assert
            .That(said)
            .Contains(
                "'CREATE MATERIALIZED VIEW' that 'goodb migration script' writes, with its indexes"
            );

        await Assert.That(said).Contains(Dropped);

        await database.ExecuteAsync(
            $"DROP MATERIALIZED VIEW app.paid_sale; {string.Join(";", CreationsIn(Kept))}"
        );

        await Assert.That(await HasItAsync(database, role)).IsEqualTo("false|");
        await AssertCorrectedAsync(database, Kept);
    }

    // Its types are compared through a temporary view.
    [Test]
    public async Task Both_ways_are_told_where_the_columns_cannot_be_compared()
    {
        await using var database = await AppliedAsync(Views);
        var role = $"asking_{Guid.NewGuid():N}";

        await database.ExecuteAsync(
            $"DROP VIEW app.paid_id, app.paid_sale; CREATE VIEW app.paid_sale {Invoker} AS SELECT id FROM app.sale; "
                + $"CREATE VIEW app.paid_id {Invoker} AS SELECT p.id FROM app.paid_sale p; "
                + $"CREATE ROLE {role} LOGIN PASSWORD 'asking'; GRANT USAGE ON SCHEMA app, goodb TO {role}; "
                + $"GRANT SELECT ON ALL TABLES IN SCHEMA app, goodb TO {role}; "
                + "DO $$ BEGIN EXECUTE format('REVOKE TEMP ON DATABASE %I FROM PUBLIC', current_database()); END $$"
        );

        var asking = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Username = role,
            Password = "asking",
        };

        await using var source = Goodb.Provider.PostgreSql.GoodbPostgres.CreateDataSource(
            asking.ConnectionString
        );

        var said = Said(await StatusAsync(source, Views));

        await Assert.That(said).Contains(Replaceable);
        await Assert.That(said).Contains("Where PostgreSQL refuses that");
        await Assert.That(said).Contains("Drop it");
        await Assert.That(said).Contains(Dropped);
    }

    private static string Said(MigrationStatus status) =>
        status
            .Divergences.Select(x => x.Message)
            .Concat(status.Warnings)
            .Single(x =>
                x.StartsWith("The view \"app\".\"paid_sale\"", StringComparison.Ordinal)
                && !x.Contains("Run ALTER VIEW")
            );

    private static async Task AssertCorrectedAsync(AppliedDatabase database, string views)
    {
        var status = await StatusAsync(database, views);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static async Task<AppliedDatabase> AppliedAsync(string views)
    {
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("tables", Tables), ("views", views))
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        return database;
    }

    // Changes the view, and then gives it to a role.
    private static async Task<string> GivenToAsync(
        AppliedDatabase database,
        string changed,
        string kind = "VIEW"
    )
    {
        var role = $"reader_{Guid.NewGuid():N}";

        await database.ExecuteAsync(
            $"{changed}; CREATE ROLE {role}; GRANT SELECT ON app.paid_sale TO {role}; COMMENT ON {kind} app.paid_sale IS 'what was paid'"
        );

        return role;
    }

    private static async Task<string> HasItAsync(AppliedDatabase database, string role) =>
        (
            await database.RowsAsync(
                $"SELECT has_table_privilege('{role}', 'app.paid_sale', 'SELECT')::text, coalesce(obj_description('app.paid_sale'::regclass), '')"
            )
        ).Single();

    // The record of the migration holds its statements too, and comes before them.
    private static string[] CreationsIn(string views) =>
        [
            .. MigrationScript
                .Write(Directory(("tables", Tables), ("views", views)).Sequence, "1")
                .Script!.Split('\n')
                .Where(x => CreationOf().IsMatch(x))
                .Reverse()
                .DistinctBy(x => x.Split('(')[0])
                .Reverse()
                .Select(x => x.TrimEnd().TrimEnd(';')),
        ];

    private static Task<MigrationStatus> StatusAsync(AppliedDatabase database, string views) =>
        StatusAsync(database.DataSource, views);

    private static async Task<MigrationStatus> StatusAsync(
        Goodb.Abstractions.Providers.IDataSource source,
        string views
    ) =>
        await new MigrationStatusReader(
            Directory(("tables", Tables), ("views", views)).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(source, null);

    [GeneratedRegex("Run: (?<sql>CREATE OR REPLACE VIEW [^;]*;)")]
    private static partial Regex StatementOf();

    [GeneratedRegex("^CREATE (VIEW|MATERIALIZED VIEW|UNIQUE INDEX \"paid_sale)")]
    private static partial Regex CreationOf();
}
