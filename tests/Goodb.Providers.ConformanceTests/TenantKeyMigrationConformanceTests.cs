using Goodb.Migrations.Applying;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 062: migrations that give a column of a composite key the default of a session value.</summary>
public sealed class TenantKeyMigrationConformanceTests
{
    private const string North = "11111111-1111-1111-1111-111111111111";

    private const string Created = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Note { tenant_id: Uuid; id: Int; text: String; rules { primary(tenant_id, id); } }
        """;

    private const string Rows =
        "sql { INSERT INTO app.note (tenant_id, id, text) VALUES ('" + North + "', 1, 'kept'); }";

    private const string Added =
        "module app; alter entity Note { alter tenant_id: Uuid @default(session::tenant_id); }";

    private const string Dropped = "module app; alter entity Note { alter tenant_id: Uuid; }";

    private const string ByHand =
        "BEGIN; SELECT set_config('app.tenant_id', '"
        + North
        + "', true); "
        + "INSERT INTO app.note (id, text) VALUES (2, 'by hand'); COMMIT;";

    private const string ColumnDefault =
        "SELECT coalesce(column_default, '') FROM information_schema.columns "
        + "WHERE table_schema = 'app' AND table_name = 'note' AND column_name = 'tenant_id'";

    [Test]
    public async Task A_first_migration_gives_the_column_of_the_key_its_default()
    {
        await using var database = await AppliedAsync(
            Created.Replace(
                "{ tenant_id: Uuid;",
                "{ tenant_id: Uuid @default(session::tenant_id);"
            ),
            Rows
        );

        await database.ExecuteAsync(ByHand);

        await Assert.That(await CountAsync(database)).IsEqualTo("2");
    }

    [Test]
    public async Task A_default_is_added_to_a_column_of_the_key_of_a_table_that_has_rows()
    {
        await using var database = await AppliedAsync(Created, Rows, Added);

        await database.ExecuteAsync(ByHand);

        await Assert.That(await CountAsync(database)).IsEqualTo("2");
    }

    [Test]
    public async Task A_default_of_a_column_of_the_key_is_dropped()
    {
        await using var database = await AppliedAsync(Created, Rows, Added, Dropped);

        await Assert.That((await database.RowsAsync(ColumnDefault)).Single()).IsEmpty();
        await Assert.That(await CountAsync(database)).IsEqualTo("1");
    }

    // 'apply' sets no value of the session, so the default has none for the rows that are there.
    [Test]
    public async Task A_required_member_of_a_session_value_is_refused_over_rows_with_the_reason()
    {
        await using var database = await AppliedAsync(Created, Rows);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(
                Created,
                Rows,
                "module app; alter entity Note { add owner: Uuid @default(session::tenant_id); }"
            ),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Message).Contains("they have no value for \"owner\"");
    }

    [Test]
    public async Task SQLite_applies_the_same_migrations()
    {
        await using var database = SqliteAppliedDatabase.Create();

        // SQLite keeps the module in the name of the table.
        await database.AppliesAsync(
            Created,
            Rows.Replace("app.note", "\"app.note\""),
            Added,
            Dropped
        );

        var rows = await database.RowsAsync("SELECT count(*) FROM \"app.note\"");

        await Assert.That(rows.Single()).IsEqualTo("1");
    }

    private static async Task<AppliedDatabase> AppliedAsync(params string[] texts)
    {
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(texts),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        return database;
    }

    private static async Task<string> CountAsync(AppliedDatabase database) =>
        (
            await database.RowsAsync(
                $"SELECT count(*)::text FROM app.note WHERE tenant_id = '{North}'"
            )
        ).Single();
}
